using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using MODAC2.Online;
using MODAC2.Server;

namespace AC2ModL;

/// <summary>
/// The Legions world as a side world of www.mod-ac2.net, the way AC1 is (www.mod-ac2.net/ac1/b): the game's UDP travels inside an encrypted
/// WebSocket to wss://www.mod-ac2.net/legions/b, where the site's Worker passes it on to the host PC's own tunnel. This is the Player's joining
/// bridge (Tunnel/TunnelClient.cs, copied from the MOD-AC2S server): it signs in with the account and a password (the host checks a proof; the
/// password never travels), then listens on 127.0.0.1 where the Legions client is pointed. The launcher must stay open while the game plays.
/// </summary>
internal sealed class SideWorldBridge : IDisposable
{
    public const string Site = "www.mod-ac2.net";
    public static readonly Uri SiteEndpoint = new($"wss://{Site}/legions/b");
    public static readonly Uri StatusUrl = new($"https://{Site}/legions/status");

    /// <summary>
    /// The world's join code. Like Kingsland's it is public: the world is open to anyone who has the launcher, and each account's password guards
    /// that account. It tells the host's bridge which world a connection means.
    /// </summary>
    public const string Code = "legions-open-world-2026";

    private CancellationTokenSource? _stop;
    private Task<int>? _running;

    public int Port { get; private set; }
    public bool Running => _running is { IsCompleted: false };
    public event Action<string>? Disconnected;

    /// <summary>Signs in and opens the bridge on a free UDP pair; null when connected (then <see cref="Port"/> is where the game is pointed), else the reason.</summary>
    public async Task<string?> ConnectAsync(Uri endpoint, string code, string account, string password, Action<string, bool> log, CancellationToken cancel)
    {
        Stop();
        if (!TunnelLink.IsValidToken(code)) return "The world's join code is not valid.";
        Port = FreeUdpPair(9200);
        if (Port == 0) return "No free UDP ports were found for the connection (tried 9200 to 9400).";

        var outcome = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? lastWarning = null;
        void Watch(string line, bool warning)
        {
            log(line, warning);
            if (line.Contains(TunnelLink.JoinedText)) outcome.TrySetResult(null);
            else if (warning) lastWarning = line;
        }
        Log.Written += Watch;
        try
        {
            _stop = new CancellationTokenSource();
            var stop = _stop.Token;
            // lan: the site's world is reached only through the site, never by a broadcast on this network; a private world is first asked for on
            // this network (its host's own PC and network cannot use its public address), then at the address given.
            // allowNewAccount: false: a name that does not exist is not created by signing in (REGISTER does that, with a PIN code of its own).
            var client = new TunnelClient(endpoint, code, Port, account, password, lan: IsPrivateWorld(endpoint), allowNewAccount: false);
            _running = Task.Run(() => client.RunAsync(stop));
            _ = _running.ContinueWith(_ =>
            {
                var reason = lastWarning ?? "The connection to the world ended.";
                if (!outcome.TrySetResult(reason) && !stop.IsCancellationRequested) Disconnected?.Invoke(reason);
            }, TaskScheduler.Default);

            var finished = await Task.WhenAny(outcome.Task, Task.Delay(TimeSpan.FromSeconds(30), cancel));
            if (finished != outcome.Task) { Stop(); return cancel.IsCancellationRequested ? "Cancelled." : "The world did not answer in time."; }
            if (outcome.Task.Result is { } failure) { Stop(); return failure; }
            return null;
        }
        catch { Stop(); throw; }
        finally { Log.Written -= Watch; }
    }

    /// <summary>
    /// Registers a new account on the world: its name and the PIN code that becomes its password. Nothing else happens (no game, no bridge). The PIN is
    /// never sent: the host's challenge gives a salt, and only the check value made from the PIN and that salt goes back. Null when registered, else the reason.
    /// </summary>
    public static Task<string?> RegisterAsync(Uri endpoint, string code, string account, string pin, CancellationToken cancel)
    {
        if (!TunnelLink.IsValidToken(code)) return Task.FromResult<string?>("The world's join code is not valid.");
        return new TunnelClient(endpoint, code, 0, account, pin, lan: IsPrivateWorld(endpoint)).RegisterAsync(cancel);
    }

    /// <summary>Whether an endpoint is a private world's (any address but www.mod-ac2.net's).</summary>
    private static bool IsPrivateWorld(Uri endpoint) => !endpoint.Host.Equals(Site, StringComparison.OrdinalIgnoreCase);

    public void Stop()
    {
        try { _stop?.Cancel(); } catch (ObjectDisposedException) { }
        _stop?.Dispose();
        _stop = null;
        _running = null;
    }

    public void Dispose() => Stop();

    /// <summary>A UDP port pair (the game's logon port and the next) free on 127.0.0.1, searching upward from <paramref name="first"/>; 0 when none.</summary>
    private static int FreeUdpPair(int first)
    {
        for (var port = first; port < first + 200; port += 2)
        {
            try
            {
                using var a = new UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
                using var b = new UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port + 1));
                return port;
            }
            catch (SocketException) { /* taken: the next pair */ }
        }
        return 0;
    }

    /// <summary>Whether the world answers right now: true, false, or null when the site could not be asked (no network, no answer in six seconds).</summary>
    public static async Task<(bool? Online, int? Players)> AskStatusAsync(CancellationToken cancel = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AC2ModL");
            using var response = await http.GetAsync(StatusUrl, cancel);
            if (!response.IsSuccessStatusCode) return (null, null); // the site has no Legions side yet
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            var online = document.RootElement.TryGetProperty("online", out var o) && o.ValueKind == JsonValueKind.True;
            int? players = document.RootElement.TryGetProperty("players", out var p) && p.TryGetInt32(out var n) ? n : null;
            return (online, players);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or OperationCanceledException) { return (null, null); }
    }
}
