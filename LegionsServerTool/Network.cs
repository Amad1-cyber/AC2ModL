using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LegionsServerTool;

/// <summary>This PC on its network and the internet: its addresses, its public address, Windows Firewall, and whether a port answers.</summary>
public static class Network
{
    /// <summary>This PC's IPv4 addresses on its networks (up, not loopback), wired before Wi-Fi, with the adapter's name.</summary>
    public static List<(string Address, string Adapter)> LanAddresses()
    {
        var list = new List<(string, string, int)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var rank = nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 2;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(unicast.Address) &&
                    !unicast.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    list.Add((unicast.Address.ToString(), nic.Name, rank));
        }
        return list.OrderBy(a => a.Item3).ThenBy(a => a.Item1, StringComparer.Ordinal).Select(a => (a.Item1, a.Item2)).ToList();
    }

    /// <summary>10.x, 172.16-31.x, 192.168.x: an address of a home or office network, never one the internet reaches.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork &&
               (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168));
    }

    /// <summary>100.64 to 100.127: the provider's shared address (carrier-grade NAT), which players on the internet cannot reach.</summary>
    public static bool IsSharedByProvider(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork && b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    /// <summary>
    /// This network's public IPv4 address as the internet sees it (asked of Cloudflare's own trace page when the host presses FIND;
    /// only the address comes back). Null when it could not be asked.
    /// </summary>
    public static async Task<string?> PublicAddressAsync(CancellationToken cancel)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var text = await http.GetStringAsync("https://1.1.1.1/cdn-cgi/trace", cancel);
            var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("ip=", StringComparison.Ordinal));
            return line is not null && IPAddress.TryParse(line[3..].Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? ip.ToString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    /// <summary>Whether something accepts a TCP connection at that address and port within a second and a half.</summary>
    public static async Task<bool> AnswersAsync(string address, int port, CancellationToken cancel)
    {
        try
        {
            using var tcp = new TcpClient();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(1.5));
            await tcp.ConnectAsync(address, port, limit.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return false; }
    }

    /// <summary>Whether a TCP port is free on this PC (nothing listens on it).</summary>
    public static bool IsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }

    /// <summary>
    /// Asks Windows (with its own permission prompt) to let the players' TCP port in through Windows Firewall, for private networks only
    /// or for every network (a rented server, or players on the internet). True when the rule was added.
    /// </summary>
    public static bool AllowThroughFirewall(int port, bool everyNetwork)
    {
        var name = $"Legions Server Tool (TCP {port})";
        var arguments = $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol=TCP localport={port} profile={(everyNetwork ? "any" : "private")}";
        try
        {
            using var process = Process.Start(new ProcessStartInfo("netsh", arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            process?.WaitForExit(15000);
            return process?.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // the permission prompt was declined
    }
}
