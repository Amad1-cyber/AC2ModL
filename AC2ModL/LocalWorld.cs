using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace AC2ModL;

/// <summary>
/// The Legions world that runs on this PC: the MODAC2 engine and the Legions data it serves, kept under %LOCALAPPDATA%\AC2ModL\servers.
/// PLAY LEGIONS can point the client at it directly (THIS PC), and HOST ONLINE opens it to www.mod-ac2.net/legions so other people can join.
/// </summary>
internal static class LocalWorld
{
    public const string Host = "127.0.0.1";
    public const int Port = 9100;

    private static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AC2ModL", "servers");

    public static string ServerExe => Path.Combine(Root, "modac2-legions", "build", "server", "MODAC2.Server.exe");
    public static string EngineFolder => Path.Combine(Root, "modac2-legions", "build", "server");
    public static string WorldFolder => Path.Combine(Root, "legions-world");
    public static string Dats => Path.Combine(WorldFolder, "dats");
    /// <summary>The characters this world saves, and beside them the PIN codes (passwords) of the accounts that join through the site.</summary>
    public static string CharactersFile => Path.Combine(WorldFolder, "characters.json");
    public static string AccountsFile => Path.Combine(WorldFolder, "accounts.json");
    public static readonly string[] DataFiles = ["portal.dat", "cell_1.dat", "local_English.dat"];
    private static string OutLog => Path.Combine(WorldFolder, "server.out.log");
    private static string ErrLog => Path.Combine(WorldFolder, "server.err.log");

    /// <summary>
    /// The installed engine's version and build ("1.0.9.223"), read from the program's own details; null when there is no engine or it does not say.
    /// </summary>
    public static Version? EngineVersion()
    {
        foreach (var file in new[] { Path.ChangeExtension(ServerExe, ".dll"), ServerExe })
        {
            try
            {
                if (File.Exists(file) && Version.TryParse(FileVersionInfo.GetVersionInfo(file).FileVersion, out var version)) return version;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* try the next one */ }
        }
        return null;
    }

    /// <summary>The engine and the Legions data files are all in place.</summary>
    public static bool Installed =>
        File.Exists(ServerExe) &&
        DataFiles.All(n => File.Exists(Path.Combine(Dats, n)));

    /// <summary>What is missing, for the log; null when <see cref="Installed"/>.</summary>
    public static string? Problem()
    {
        if (!File.Exists(ServerExe)) return $"The local Legions world is not installed on this PC (no {ServerExe}).";
        var missing = DataFiles.Where(n => !File.Exists(Path.Combine(Dats, n))).ToArray();
        return missing.Length == 0 ? null : $"The local world's data is incomplete (missing {string.Join(", ", missing)} in {Dats}).";
    }

    /// <summary>This world's server processes (the world itself and, when it is hosted online, the tunnel host in front of it), found by path (the Kingsland server has the same process name).</summary>
    private static List<Process> ServerProcesses()
    {
        var found = new List<Process>();
        foreach (var process in Process.GetProcessesByName("MODAC2.Server"))
        {
            try
            {
                if (!process.HasExited && string.Equals(process.MainModule?.FileName, ServerExe, StringComparison.OrdinalIgnoreCase)) { found.Add(process); continue; }
            }
            catch (Win32Exception) { /* not ours to inspect */ }
            catch (InvalidOperationException) { /* exited while looking */ }
            process.Dispose();
        }
        return found;
    }

    /// <summary>The world's server process (not the tunnel host); null when it is not running.</summary>
    public static Process? Running()
    {
        var tunnel = ReadPid(TunnelPidFile);
        Process? world = null;
        foreach (var process in ServerProcesses())
        {
            if (world is null && process.Id != tunnel) world = process; else process.Dispose();
        }
        return world;
    }

    /// <summary>
    /// Starts the world hidden, its output going to server.out.log / server.err.log in the world folder (the last run's logs are kept as
    /// *.prev.log), and waits until it listens. Returns null on success or when it already ran, otherwise the reason it did not.
    /// </summary>
    public static async Task<string?> EnsureRunningAsync(Action<string> progress, CancellationToken cancel = default)
    {
        if (Problem() is { } problem) return problem;
        if (Running() is { } already) { progress($"The local Legions world is already running (process {already.Id})."); return null; }

        Directory.CreateDirectory(WorldFolder);
        foreach (var log in new[] { OutLog, ErrLog })
        {
            try { if (File.Exists(log)) File.Move(log, Path.ChangeExtension(log, ".prev.log"), overwrite: true); }
            catch (IOException) { /* an old log in use is only left as it is */ }
        }

        var arguments = $"--port {Port} --bind {Host} --name Legions --dats \"{Dats}\" --data \"{Path.Combine(WorldFolder, "characters.json")}\" --dev";
        var info = new ProcessStartInfo("cmd.exe", $"/c \"\"{ServerExe}\" {arguments} > \"{OutLog}\" 2> \"{ErrLog}\"\"")
        {
            WorkingDirectory = Path.GetDirectoryName(ServerExe)!,
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        progress("Starting the local Legions world…");
        try { Process.Start(info)?.Dispose(); }
        catch (Exception ex) { return $"Could not start the local world: {ex.Message}"; }

        var started = Stopwatch.StartNew();
        while (started.Elapsed < TimeSpan.FromSeconds(120))
        {
            await Task.Delay(500, cancel);
            if (Running() is null)
            {
                if (started.Elapsed < TimeSpan.FromSeconds(3)) continue; // cmd is still starting it
                return $"The local world stopped while starting. See {ErrLog} and {OutLog}.";
            }
            if (Listening()) { progress($"The local Legions world is up ({started.Elapsed.TotalSeconds:0} s)."); return null; }
        }
        return $"The local world did not start listening within two minutes. See {OutLog}.";
    }

    private static bool Listening()
    {
        try
        {
            using var stream = new FileStream(OutLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Contains("listening on", StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
    }

    /// <summary>Stops the world (a connected player is dropped). Returns whether one was running.</summary>
    public static bool Stop()
    {
        var process = Running();
        if (process is null) return false;
        try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); }
        catch (Exception) { /* already gone */ }
        process.Dispose();
        return true;
    }
    // ---------------------------------------------------------------- hosting the world online (the side world of www.mod-ac2.net)

    /// <summary>The port the tunnel host listens on for the site's tunnel (Kingsland uses 51560, AC1 19180; below Windows' dynamic range, which clients borrow ports from).</summary>
    public const int TunnelPort = 19190;

    public static string TunnelFolder => Path.Combine(Root, "legions-tunnel");
    public static string TunnelConfig => Path.Combine(TunnelFolder, "run.yml");
    public static string OwnCloudflared => Path.Combine(TunnelFolder, "cloudflared.exe");
    private static string TunnelPidFile => Path.Combine(TunnelFolder, "tunnel-host.pid");
    private static string CloudflaredPidFile => Path.Combine(TunnelFolder, "cloudflared.pid");

    /// <summary>cloudflared.exe: the one AC2ModL downloaded (Settings), else one MOD-AC2S keeps; null when this PC has none.</summary>
    public static string? Cloudflared()
    {
        if (File.Exists(OwnCloudflared)) return OwnCloudflared;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MOD-AC2S", "cloudflared");
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "cloudflared.exe", SearchOption.AllDirectories).OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            : null;
    }

    /// <summary>What stands in the way of hosting online; null when the tunnel is set up (legions-tunnel\run.yml, made by setup-legions-tunnel.ps1) and cloudflared is here.</summary>
    public static string? OnlineProblem()
    {
        if (Problem() is { } world) return world;
        if (!File.Exists(TunnelConfig)) return "Hosting the world online is set up once by the owner of www.mod-ac2.net (setup-legions-tunnel.ps1). This PC has not been set up for it.";
        if (Cloudflared() is null) return "cloudflared is not on this PC. Open Settings (at the bottom of the window) and press DOWNLOAD next to cloudflared.";
        return null;
    }

    private static int ReadPid(string file)
    {
        try { return int.TryParse(File.ReadAllText(file).Trim(), out var pid) ? pid : 0; }
        catch (IOException) { return 0; }
    }

    private static Process? Alive(string pidFile, string processName)
    {
        var pid = ReadPid(pidFile);
        if (pid == 0) return null;
        try
        {
            var process = Process.GetProcessById(pid);
            if (!process.HasExited && process.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase)) return process;
            process.Dispose();
        }
        catch (ArgumentException) { /* no such process */ }
        return null;
    }

    public static Process? TunnelHostProcess() => Alive(TunnelPidFile, "MODAC2.Server");
    private static Process? CloudflaredProcess() => Alive(CloudflaredPidFile, "cloudflared");

    /// <summary>Whether the world is open to the site: the tunnel host and the tunnel are both up.</summary>
    public static bool HostingOnline()
    {
        using var host = TunnelHostProcess();
        using var tunnel = CloudflaredProcess();
        return host is not null && tunnel is not null;
    }

    /// <summary>
    /// Opens the world to www.mod-ac2.net: the world first, then the tunnel host in front of it (it checks each account's password before any game
    /// traffic passes) and the named tunnel that carries it to the site. Null on success, else the reason.
    /// </summary>
    public static async Task<string?> StartOnlineAsync(Action<string> progress, CancellationToken cancel = default)
    {
        if (OnlineProblem() is { } problem) return problem;
        if (await EnsureRunningAsync(progress, cancel) is { } failed) return failed;

        if (TunnelHostProcess() is null)
        {
            var known = ServerProcesses().Select(p => { var id = p.Id; p.Dispose(); return id; }).ToHashSet();
            var log = Path.Combine(WorldFolder, "tunnel-host.log");
            var arguments = $"--tunnel-host --token {SideWorldBridge.Code} --port {Port} --tunnel-port {TunnelPort} --lan-port 0 --passwords on --data \"{Path.Combine(WorldFolder, "characters.json")}\"";
            var info = new ProcessStartInfo("cmd.exe", $"/c \"\"{ServerExe}\" {arguments} > \"{log}\" 2>&1\"")
            { WorkingDirectory = Path.GetDirectoryName(ServerExe)!, CreateNoWindow = true, UseShellExecute = false };
            progress("Starting the tunnel host…");
            try { Process.Start(info)?.Dispose(); }
            catch (Exception ex) { return $"Could not start the tunnel host: {ex.Message}"; }

            // The new server process is the tunnel host (the world was already running): its id is kept so the two can be told apart.
            var started = Stopwatch.StartNew();
            while (started.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(300, cancel);
                var fresh = ServerProcesses().Where(p => !known.Contains(p.Id)).ToList();
                if (fresh.Count > 0)
                {
                    Directory.CreateDirectory(TunnelFolder);
                    File.WriteAllText(TunnelPidFile, fresh[0].Id.ToString());
                    foreach (var p in fresh) p.Dispose();
                    break;
                }
            }
            if (TunnelHostProcess() is null) return $"The tunnel host did not start. See {log}.";
            while (started.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(300, cancel);
                try
                {
                    using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    if (reader.ReadToEnd().Contains("Tunnel host listening", StringComparison.Ordinal)) break;
                }
                catch (IOException) { }
            }
        }

        if (CloudflaredProcess() is null)
        {
            progress("Opening the Legions tunnel to www.mod-ac2.net…");
            var info = new ProcessStartInfo(Cloudflared()!)
            {
                WorkingDirectory = TunnelFolder, CreateNoWindow = true, UseShellExecute = false,
                ArgumentList = { "tunnel", "--no-autoupdate", "--logfile", Path.Combine(TunnelFolder, "cloudflared.log"), "--config", TunnelConfig, "run" },
            };
            try
            {
                using var tunnel = Process.Start(info);
                if (tunnel is not null) File.WriteAllText(CloudflaredPidFile, tunnel.Id.ToString());
            }
            catch (Exception ex) { return $"Could not start the tunnel: {ex.Message}"; }
        }
        progress("The Legions world is open to www.mod-ac2.net.");
        return null;
    }

    /// <summary>Closes the world to the site (the tunnel and the tunnel host); the world itself keeps running for this PC. Returns whether anything was open.</summary>
    public static bool StopOnline()
    {
        var any = false;
        foreach (var process in new[] { CloudflaredProcess(), TunnelHostProcess() })
        {
            if (process is null) continue;
            any = true;
            try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); } catch (Exception) { }
            process.Dispose();
        }
        foreach (var file in new[] { TunnelPidFile, CloudflaredPidFile }) try { File.Delete(file); } catch (IOException) { }
        return any;
    }
}
