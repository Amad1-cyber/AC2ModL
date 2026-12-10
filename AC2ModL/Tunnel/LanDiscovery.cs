using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MODAC2.Online;

namespace MODAC2.Server;

/// <summary>
/// Players on the host's own network (Networking grade 3, 2 December 2026, your "fix networking ... connected and set right to see each other with
/// other players LAN and WAN ... LATENCY to the next grade"). Every player used to reach the host the long way round: out to Cloudflare, back down
/// the host's tunnel, even from the next room (the 1 December log shows every player, the host's own PC included, "connected through the tunnel").
/// Now the host's bridge also listens on the local network, and a player's bridge first asks the network with a broadcast on UDP
/// <see cref="DiscoveryPort"/> whether the world's host is near: the host answers with the port of its LAN listener (TCP, <see cref="DefaultLanPort"/>), and the player joins
/// there, a few milliseconds away, with the same token and the same password sign-in. No answer in under a second (or no connection): the
/// usual way through www.mod-ac2.net, as before. Only addresses of private ranges are ever answered or accepted.
/// </summary>
internal static class LanDiscovery
{
    public const int DiscoveryPort = TunnelLink.LanDiscoveryPort, DefaultLanPort = TunnelLink.LanPort;
    private const string AskPrefix = "MODAC2-LAN?1 ", AnswerPrefix = "MODAC2-LAN!1 ";

    /// <summary>A short code of the world's token, so two worlds on one network do not answer for each other.</summary>
    public static string Tag(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("lan:" + token)))[..12];

    /// <summary>Whether an address belongs to a private network (10/8, 172.16/12, 192.168/16, link-local, loopback; IPv6 loopback, link-local, unique local).</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        return false;
    }

    private static void IgnoreResets(UdpClient udp)
    {
        if (!OperatingSystem.IsWindows()) return;
        const int sioUdpConnReset = unchecked((int)0x9800000C);
        try { udp.Client.IOControl(sioUdpConnReset, new byte[4], null); } catch (Exception) { /* not every socket takes it */ }
    }

    /// <summary>The host's side: answers each ask from a private address with the port of its LAN listener, until cancelled.</summary>
    public static async Task AnswerAsync(string token, int lanPort, CancellationToken cancel, int discoveryPort = DiscoveryPort)
    {
        UdpClient udp;
        try
        {
            udp = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = false };
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
        }
        catch (SocketException ex)
        {
            Log.Warn($"Players on this network cannot find the world by itself (UDP {discoveryPort}: {ex.Message}); they join through www.mod-ac2.net as before.");
            return;
        }
        using (udp)
        {
            IgnoreResets(udp);
            var want = AskPrefix + Tag(token);
            var answer = Encoding.UTF8.GetBytes(AnswerPrefix + lanPort);
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    var received = await udp.ReceiveAsync(cancel);
                    if (!IsPrivate(received.RemoteEndPoint.Address) || Encoding.UTF8.GetString(received.Buffer) != want) continue;
                    await udp.SendAsync(answer, received.RemoteEndPoint, cancel);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { /* one bad datagram or a vanished sender must not end the answers */ }
            }
        }
    }

    /// <summary>The player's side: asks the local network where the world's host is; the address of its LAN listener, or null when nobody answers in time.</summary>
    public static async Task<Uri?> FindAsync(string token, TimeSpan wait, CancellationToken cancel, int discoveryPort = DiscoveryPort)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            IgnoreResets(udp);
            var ask = Encoding.UTF8.GetBytes(AskPrefix + Tag(token));
            var targets = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null || !IsPrivate(unicast.Address)) continue;
                    var a = unicast.Address.GetAddressBytes(); var m = unicast.IPv4Mask.GetAddressBytes();
                    targets.Add(new IPAddress(Enumerable.Range(0, 4).Select(i => (byte)(a[i] | ~m[i])).ToArray()));
                }
            }
            foreach (var target in targets)
                try { await udp.SendAsync(ask, new IPEndPoint(target, discoveryPort), cancel); }
                catch (SocketException) { /* a network that takes no broadcast */ }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(wait);
            while (!limit.IsCancellationRequested)
            {
                var received = await udp.ReceiveAsync(limit.Token);
                var text = Encoding.UTF8.GetString(received.Buffer);
                if (!IsPrivate(received.RemoteEndPoint.Address) || !text.StartsWith(AnswerPrefix, StringComparison.Ordinal)) continue;
                if (int.TryParse(text.AsSpan(AnswerPrefix.Length), out var port) && port is > 0 and < 65536)
                    return new Uri($"ws://{received.RemoteEndPoint.Address}:{port}{TunnelLink.Path}");
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        return null;
    }
}
