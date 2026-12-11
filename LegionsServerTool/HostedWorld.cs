using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace LegionsServerTool;

/// <summary>
/// A world while the tool hosts it: the Legions engine's world (on 127.0.0.1, its two UDP ports), its PIN bridge (the bridge port on
/// 127.0.0.1, and the players' port for the network or the internet), and for Cloudflare, cloudflared delivering to the bridge port.
/// The processes stop with the tool (their output comes here: the tool keeps them, and closing it would cut them off).
/// </summary>
public sealed partial class HostedWorld
{
    private Process? _world, _bridge, _tunnel;
    private readonly object _gate = new();
    /// <summary>The bridge's word on the players' port (LAN and Internet): open (true), or it could not listen there (false).</summary>
    private TaskCompletionSource<bool> _playersPort = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A line of the world's, the bridge's or cloudflared's output (warning: something went wrong). Raised off the UI thread.</summary>
    public event Action<string, bool>? Line;
    /// <summary>Raised (off the UI thread) when a process ends by itself.</summary>
    public event Action? Ended;

    public bool Running { get { lock (_gate) return _world is { HasExited: false }; } }
    /// <summary>The quick tunnel's address (https://NAME.trycloudflare.com) once cloudflared has it.</summary>
    public string? QuickTunnelAddress { get; private set; }

    [GeneratedRegex(@"https://[a-z0-9][a-z0-9-]*\.trycloudflare\.com", RegexOptions.IgnoreCase)]
    private static partial Regex QuickTunnelUrl();

    /// <summary>Starts the world, its bridge and (for Cloudflare) its tunnel. Null when they run, else why not (what started is stopped again).</summary>
    public async Task<string?> StartAsync(ServerProfile p, string exe, string? cloudflared, CancellationToken cancel)
    {
        if (Running) return "The world is already running.";
        if (!Engine.LooksLikeWorldData(p.Dats)) return $"The world data folder {p.Dats} has no portal.dat and cell_1.dat. Choose it in the world's settings.";
        if (!ServerProfile.IsValidCode(p.Code)) return "The world's join code is not valid: make a new one (HOSTING, NEW CODE).";
        foreach (var (port, what) in new[] { (p.WorldPort, "world"), (p.BridgePort, "bridge") }.Concat(p.Reach is Reach.Lan or Reach.Internet ? [(p.PlayersPort, "players'")] : []))
            if (!Network.IsFree(port)) return $"The {what} port {port} is taken on this PC (another world or program uses it). Choose another in HOSTING.";
        if (p.Reach == Reach.Cloudflare && cloudflared is null) return "A Cloudflare tunnel needs cloudflared: press DOWNLOAD CLOUDFLARED in HOSTING.";
        if (p.Reach == Reach.Cloudflare && !p.QuickTunnel && string.IsNullOrWhiteSpace(p.TunnelToken)) return "Your own Cloudflare tunnel needs its token (HOSTING): the one Cloudflare shows when you add the tunnel.";
        Directory.CreateDirectory(p.LogFolder);
        QuickTunnelAddress = null;

        var world = Launch(exe, "world", Path.Combine(p.LogFolder, "world.log"), ["--port", p.WorldPort.ToString(), "--name", p.Name.Length > 32 ? p.Name[..32].Trim() : p.Name, "--dats", p.Dats,
            "--data", p.CharactersFile, "--require-world-data", "--stop-on-input-close"], " listening on ", out var worldReady);
        lock (_gate) _world = world;
        if (await Wait(worldReady, world, TimeSpan.FromSeconds(150), cancel) is { } failed) { await StopAsync(); return "The world did not start: " + failed; }

        string[] bridgeArgs = ["--tunnel-host", "--token", p.Code, "--port", p.WorldPort.ToString(), "--tunnel-port", p.BridgePort.ToString(), "--passwords", "on", "--data", p.CharactersFile];
        if (p.Reach is Reach.Lan or Reach.Internet) bridgeArgs = [.. bridgeArgs, "--lan-port", p.PlayersPort.ToString()];
        if (p.Reach == Reach.Internet) bridgeArgs = [.. bridgeArgs, "--wan", "on"];
        _playersPort = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var bridge = Launch(exe, "bridge", Path.Combine(p.LogFolder, "bridge.log"), bridgeArgs, "Tunnel host listening", out var bridgeReady);
        lock (_gate) _bridge = bridge;
        if (await Wait(bridgeReady, bridge, TimeSpan.FromSeconds(30), cancel) is { } bridgeFailed) { await StopAsync(); return "The bridge did not start: " + bridgeFailed; }
        // The players' port opens just after: a world nobody could join must not look as if it runs.
        if (p.Reach is Reach.Lan or Reach.Internet)
        {
            bool open;
            try { open = await _playersPort.Task.WaitAsync(TimeSpan.FromSeconds(10), cancel); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { open = false; }
            if (!open) { await StopAsync(); return $"The players' port {p.PlayersPort} could not be opened (another program may use it): choose another in HOSTING."; }
        }

        if (p.Reach == Reach.Cloudflare)
        {
            string[] tunnelArgs = p.QuickTunnel
                ? ["tunnel", "--no-autoupdate", "--url", $"http://127.0.0.1:{p.BridgePort}"]
                : ["tunnel", "--no-autoupdate", "run", "--token", p.TunnelToken!];
            var tunnel = Launch(cloudflared!, "cloudflared", Path.Combine(p.LogFolder, "cloudflared.log"), tunnelArgs,
                p.QuickTunnel ? "\u0001" : "Registered tunnel connection", out var tunnelReady, hide: p.QuickTunnel ? null : p.TunnelToken);
            lock (_gate) _tunnel = tunnel;
            if (await Wait(tunnelReady, tunnel, TimeSpan.FromSeconds(60), cancel) is { } tunnelFailed) { await StopAsync(); return "The Cloudflare tunnel did not start: " + tunnelFailed; }
        }
        return null;
    }

    /// <summary>Stops the tunnel, the bridge and the world (players are disconnected).</summary>
    public async Task StopAsync()
    {
        Process?[] all;
        lock (_gate) { all = [_tunnel, _bridge, _world]; _tunnel = _bridge = _world = null; }
        foreach (var process in all.OfType<Process>())
        {
            try
            {
                if (process.HasExited) continue;
                if (process.StartInfo.FileName.EndsWith("cloudflared.exe", StringComparison.OrdinalIgnoreCase)) { process.Kill(); continue; }
                process.StandardInput.WriteLine("stop");
                process.StandardInput.Flush();
                if (!await Task.Run(() => process.WaitForExit(15000))) process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
        }
        QuickTunnelAddress = null;
    }

    /// <summary>How many players the bridge has signed in now (its page's X-Players), or null when it does not answer.</summary>
    public static async Task<int?> PlayersAsync(ServerProfile p)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var response = await http.GetAsync($"http://127.0.0.1:{p.BridgePort}/");
            return response.Headers.TryGetValues("X-Players", out var values) && int.TryParse(values.FirstOrDefault(), out var n) ? n : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    private Process Launch(string exe, string name, string logFile, string[] arguments, string readyText, out TaskCompletionSource ready, string? hide = null)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)!,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new InvalidOperationException($"{name} could not start.");
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ready = signal;
        var log = new StreamWriter(logFile, append: true, Encoding.UTF8) { AutoFlush = true };
        log.WriteLine($"---- {DateTime.Now:yyyy-MM-dd HH:mm:ss} {name} started");
        async Task Pump(StreamReader reader, bool errors)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var shown = hide is { Length: > 0 } ? line.Replace(hide, "(token)") : line; // a named tunnel's token never reaches the log
                lock (log) log.WriteLine(shown);
                if (line.Contains(readyText, StringComparison.OrdinalIgnoreCase)) signal.TrySetResult();
                if (name == "bridge" && (line.Contains("Direct play:", StringComparison.Ordinal) || line.Contains("LAN play:", StringComparison.Ordinal))) _playersPort.TrySetResult(true);
                if (name == "bridge" && line.Contains("Could not listen for players", StringComparison.Ordinal)) _playersPort.TrySetResult(false);
                if (name == "cloudflared" && QuickTunnelUrl().Match(line) is { Success: true } url && !url.Value.Contains("api.trycloudflare", StringComparison.OrdinalIgnoreCase))
                {
                    QuickTunnelAddress = url.Value.ToLowerInvariant();
                    signal.TrySetResult(); // a quick tunnel is ready once it has its address
                }
                var warning = errors && name != "cloudflared" || line.Contains(" WRN ", StringComparison.Ordinal) || line.Contains("ERR", StringComparison.Ordinal) ||
                              line.Contains("Could not", StringComparison.Ordinal) || line.Contains("Refused", StringComparison.Ordinal);
                Line?.Invoke($"[{name}] {shown}", warning);
            }
        }
        _ = Task.WhenAll(Pump(process.StandardOutput, false), Pump(process.StandardError, true)).ContinueWith(_ =>
        {
            lock (log) { log.WriteLine($"---- {DateTime.Now:yyyy-MM-dd HH:mm:ss} {name} ended"); log.Dispose(); }
            signal.TrySetException(new InvalidOperationException($"{name} ended (exit {(process.HasExited ? process.ExitCode : -1)})."));
            bool mine; lock (_gate) mine = process == _world || process == _bridge || process == _tunnel;
            if (mine) Ended?.Invoke();
        }, TaskScheduler.Default);
        return process;
    }

    private static async Task<string?> Wait(TaskCompletionSource ready, Process process, TimeSpan within, CancellationToken cancel)
    {
        try { await ready.Task.WaitAsync(within, cancel); return null; }
        catch (TimeoutException) { return $"no answer within {within.TotalSeconds:0} seconds (its log in the world's logs folder says more)."; }
        catch (OperationCanceledException) { return "cancelled."; }
        catch (InvalidOperationException ex) { return ex.Message + " Its log in the world's logs folder says why."; }
    }
}
