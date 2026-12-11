using System.Net;
using System.Net.Sockets;
using System.Reflection;
using MODAC2.Online;

namespace MODAC2.Server;

internal static class Log
{
    private static StreamWriter? _file;
    private static readonly object FileLock = new();
    private const long RotateAt = 4 * 1024 * 1024;

    /// <summary>
    /// Keeps a copy of the log next to the saved characters, so what a real game session sent and was answered with is
    /// still there once the launcher's Activity pane is closed. The previous file is kept as <c>.old</c> when it grows large.
    /// </summary>
    public static void Open(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > RotateAt) File.Move(path, path + ".old", overwrite: true);
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            lock (FileLock) _file = new StreamWriter(stream) { AutoFlush = true };
            WriteFile($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} ---- server started ----");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} WARNING Could not open the log file {path}: {ex.Message}");
        }
    }

    private static void WriteFile(string line)
    {
        lock (FileLock)
        {
            try { _file?.WriteLine(line); }
            catch (IOException) { _file = null; }
        }
    }

    public static void Info(string message)
    {
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");
        WriteFile($"{DateTime.Now:HH:mm:ss.fff} {message}");
        _capture?.Add(message);
    }

    [ThreadStatic] private static List<string>? _capture;

    /// <summary>Runs <paramref name="action"/> and returns what it logged on this thread (a host command's answer).</summary>
    public static IReadOnlyList<string> Capture(Action action)
    {
        var previous = _capture;
        var lines = new List<string>();
        _capture = lines;
        try { action(); }
        finally { _capture = previous; }
        return lines;
    }

    /// <summary>Detail for the log file only (the launcher's Activity pane stays readable).</summary>
    public static void Trace(string message) => WriteFile($"{DateTime.Now:HH:mm:ss.fff}   {message}");

    public static void Warn(string message) => Info("WARNING " + message);
}

internal static class Program
{
    /// <summary>
    /// <c>--set-password NAME [--admin] [--data characters.json]</c>: sets the account's password for the online world in
    /// <c>accounts.json</c> beside the saved characters (only a salt and the stored key made from it are kept), from the
    /// environment variable ACCOUNT_PASSWORD so it never appears on a command line; <c>--admin</c> also adds the account to
    /// <c>admins.json</c>.
    /// </summary>
    private static int SetPassword(string account, string data, bool admin)
    {
        var password = Environment.GetEnvironmentVariable("ACCOUNT_PASSWORD") ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(account, @"^[A-Za-z0-9_.\-]{1,32}$"))
        { Console.WriteLine("An account name has 1 to 32 letters, digits, dots, dashes or underscores."); return 2; }
        if (password.Length is < AccountPasswords.MinLength or > AccountPasswords.MaxLength)
        { Console.WriteLine($"Put the password ({AccountPasswords.MinLength} to {AccountPasswords.MaxLength} characters) in ACCOUNT_PASSWORD."); return 2; }
        var folder = Path.GetDirectoryName(Path.GetFullPath(data))!;
        var store = Path.Combine(folder, "accounts.json");
        new AccountPasswords(store).Set(account, password, DateTimeOffset.UtcNow);
        Console.WriteLine($"The password of {account} is set in {store} (only its salted check value is kept).");
        if (admin)
        {
            new AdminList(Path.Combine(folder, "admins.json")).Change(account, true);
            Console.WriteLine($"{account} is an admin: the host's commands in game chat (@host), from this PC or through the online world.");
        }
        return 0;
    }

    private static int Main(string[] args)
    {
        var port = 9000;
#if OPEN_EDITION
        var address = IPAddress.Any;
#else
        var address = IPAddress.Loopback;
#endif
        var name = "Kingsland"; // the world's name, as the game's server list shows it
        string? publicAddress = null;
        var verbose = false;
        var dev = false;
        var tunnelHost = false;
        var tunnelPort = 29500;
        var lanPort = 0; // players on the host's own network join directly (LanDiscovery.cs); 0: not offered
        var wan = false; // --wan on: the --lan-port listener also takes players from the internet (a forwarded port, or a rented server's public address)
        var token = "";
        var join = "";
        var data = Path.Combine(AppContext.BaseDirectory, "characters.json");
        var dats = "";
        var refuseFastMoves = true;
        var titleSeconds = 0f;
        var passwords = false;
        var account = "";
        var cloud = false;
        string? setPassword = null;
        var makeAdmin = false;
        var changePassword = false; // with --join: change the account's password on the world instead of joining it (account grade 3)
        var logChat = false;
        var requireWorldData = false;
        var stopOnInputClose = false;
        string? editorRuntime = null;
        string? worldCraft = null;
        var craftExport = false;

        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : "";
            switch (args[i])
            {
                case "--port" when int.TryParse(value, out var p) && p is > 0 and < 65535: port = p; i++; break;
                case "--bind" when IPAddress.TryParse(value, out var a): address = a; i++; break;
                case "--name" when value.Length is > 0 and <= 32: name = value; i++; break;
                // The public address players reach the world at (0.4.55: the background host gives www.mod-ac2.net), told on arrival.
                case "--address" when value.Length is > 0 and <= 64 && Uri.CheckHostName(value) is UriHostNameType.Dns or UriHostNameType.IPv4: publicAddress = value; i++; break;
                case "--verbose": verbose = true; break;
                case "--dev": dev = true; break;
                // A development world writes every chat line a player is sent to its log (the real-game check reads what the game was told).
                case "--log-chat": logChat = true; break;
                case "--data" when value.Length > 0: data = value; i++; break;
                case "--dats" when value.Length > 0: dats = value; i++; break;
                case "--require-world-data": requireWorldData = true; break;
                case "--stop-on-input-close": stopOnInputClose = true; break;
                case "--editor-runtime" when value.Length > 0: editorRuntime = value; i++; break;
                case "--world-craft" when value.Length > 0: worldCraft = value; i++; break;
                case "--craft-export": craftExport = true; break;
                case "--tunnel-host": tunnelHost = true; break;
                case "--tunnel-port" when int.TryParse(value, out var tp) && tp is > 0 and < 65535: tunnelPort = tp; i++; break;
                case "--lan-port" when int.TryParse(value, out var lp) && lp is >= 0 and < 65535: lanPort = lp; i++; break;
                case "--wan" when value is "on" or "off": wan = value == "on"; i++; break;
                case "--token" when value.Length > 0: token = value; i++; break;
                case "--join" when value.Length > 0: join = value; i++; break;
                case "--movecheck" when value is "log" or "refuse": refuseFastMoves = value == "refuse"; i++; break;
                // Seconds the game's loading screen (a Remastery copy's Kingsland title page) stays before the character list (0.4.66).
                case "--title-seconds" when float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ts) && ts is >= 0 and <= 15:
                    titleSeconds = ts; i++; break;
                case "--passwords" when value is "on" or "off": passwords = value == "on"; i++; break;
                case "--account" when value.Length is > 0 and <= 32: account = value; i++; break;
                case "--cloud": cloud = true; break;
                // The host sets an account's password for the online world (the password comes from ACCOUNT_PASSWORD, never the
                // command line); --admin also lets that account use the host's commands in game chat.
                case "--set-password" when value.Length is > 0 and <= 32: setPassword = value; i++; break;
                case "--admin": makeAdmin = true; break;
                // With --join: sets a new password on the world for --account (the current one in BRIDGE_PASSWORD, the new one in BRIDGE_NEW_PASSWORD) and exits.
                case "--change-password": changePassword = true; break;
                // The live world's clock for tests (content updates and community events by date): "yyyy-MM-dd HH:mm".
                case "--live-now" when DateTime.TryParseExact(value, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd"], System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var liveNow):
                    LiveWorld.SetNow(liveNow); i++; break;
                default:
                    Console.WriteLine("Usage: MODAC2.Server [--port 9000] [--bind 0.0.0.0] [--name Kingsland] [--address www.example.net] " +
                                      "[--dats \"GAME FOLDER\"] [--require-world-data] [--stop-on-input-close] [--editor-runtime DIR] [--world-craft FILE] [--craft-export] [--data characters.json] [--movecheck refuse|log] [--title-seconds 4] [--verbose] [--dev]\n" +
                                      "       MODAC2.Server --tunnel-host --token TOKEN [--port 9000] [--tunnel-port 29500] [--lan-port 9450 [--wan on]] [--passwords on|off] [--data characters.json]\n" +
                                      "       MODAC2.Server --join wss://host/b#TOKEN [--port 9000] [--account NAME]  (password in BRIDGE_PASSWORD)\n" +
                                      "       MODAC2.Server --join wss://host/b#TOKEN --account NAME --change-password  (current in BRIDGE_PASSWORD, new in BRIDGE_NEW_PASSWORD)\n" +
                                      "       MODAC2.Server --cloud --dats \"GAME FOLDER\" [--data characters.json]  (JOIN_TOKEN, ADMIN_TOKEN, SAVE_URL, PORT)");
                    return 2;
            }
        }

        if (setPassword is not null) return SetPassword(setPassword, data, makeAdmin);

        if (stopOnInputClose) Console.OutputEncoding = System.Text.Encoding.UTF8;
        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!tunnelHost && join.Length == 0)
            try
            {
                Log.Open(craftExport && editorRuntime is not null
                    ? Path.Combine(Directory.CreateDirectory(editorRuntime).FullName, "craft-export.log")
                    : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(data)) ?? AppContext.BaseDirectory, "server.log"));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { /* the console log still works */ }
        // A cloud world's log goes to Cloudflare: it names the world, not the program.
        Log.Info(cloud ? $"{name} world server {version}" : $"MOD-AC2S Legions server {version}");
        // A world's own rules (rules.json beside its characters, ServerRules.cs, written by the Legions Server Tool): with a rules file
        // the test commands follow the rules, not --dev. Without one nothing changes.
        if (!craftExport)
        {
            ServerRules.Load(data);
            if (ServerRules.Loaded) dev = ServerRules.Current.DevWorld;
        }

        if (tunnelHost || join.Length > 0)
            return RunBridge(tunnelHost, join, port, address, tunnelPort, lanPort, token, passwords, data, account,
                             Environment.GetEnvironmentVariable("BRIDGE_PASSWORD") ?? "", changePassword, wan);
        if (cloud)
        {
            if (dats.Length == 0) { Log.Warn("--cloud needs --dats with the world data."); return 2; }
            return CloudWorld.Run(dats, data, name, verbose);
        }

#if !OPEN_EDITION
        // The public entrance is the authenticated bridge at www.mod-ac2.net.
        // Old saved launcher arguments must not reopen an unauthenticated LAN listener.
        address = IPAddress.Loopback;
#endif

        // A world started with its own --data file (the Legions world: <world folder>\characters.json) keeps its World Craft document and the
        // editor's files beside it, in the same folder, unless they are named: World Craft 3 opens that folder as the world. Without --data
        // the engine keeps its old places (content\world-craft.json and editor-runtime beside the program).
        if (Array.IndexOf(args, "--data") >= 0)
        {
            var dataFolder = Path.GetDirectoryName(Path.GetFullPath(data));
            if (!string.IsNullOrEmpty(dataFolder))
            {
                editorRuntime ??= Path.Combine(dataFolder, "editor-runtime");
                worldCraft ??= Path.Combine(dataFolder, "world-craft.json");
            }
        }

        // World Craft's export (0.5.4): the world read from its game data into the editor's files, then the end; no saved
        // characters are read or backed up, and nothing answers on a network.
        if (craftExport) return CraftExport(dats, editorRuntime, worldCraft);

        CharacterStore characters;
        try
        {
            characters = new CharacterStore(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log.Warn($"Could not read {data}: {ex.Message}");
            return 1;
        }
        Log.Info($"{characters.Count} saved character(s) in {Path.GetFullPath(data)}.");
        var (backedUp, backup) = CharacterBackups.Make(data, DateTime.Now);
        if (backedUp) Log.Info(backup); else Log.Warn(backup);

        WorldData? world = null;
        if (dats.Length == 0)
            Log.Warn("No --dats game folder given: characters work, but nobody can enter the world.");
        else
        {
            try
            {
                world = WorldData.Load(dats);
                Log.Info($"World records read from {dats}.");
            }
            catch (Exception ex)
            {
                // Login and characters still work without the game data.
                Log.Warn($"Could not read the game data in {dats}: {ex.Message} Nobody can enter the world.");
            }
        }

        if (requireWorldData && world is null) return 1;

        try
        {
            Connection.LogChat = logChat && dev;
            using var server = new GameServer(address, port, name, characters, world, verbose, dev, editorRuntime, worldCraft) { RefuseFastMoves = refuseFastMoves, PublicAddress = publicAddress, TitleSeconds = titleSeconds };
            if (publicAddress is not null) Log.Info($"Public address: {publicAddress} (the game is told it on arrival).");
            if (dev) Log.Info("Developer chat commands are on: @hunt moves next to an easy creature that drops loot, @start returns to the starting place.");
            Log.Info(refuseFastMoves
                ? $"Movement check: moves faster than {MovementTracker.MaxSpeed:0} m/s are refused (the player is put back). --movecheck log only logs them."
                : "Movement check: moves faster than anyone can run are only logged (--movecheck log).");
            using var cancel = StopOnRequest(server.ExecuteHostCommand, stopOnInputClose);
            Log.Info($"World '{name}' listening on {address}, UDP {port} and {port + 1}.");
            server.Run(cancel.Token);
            return 0;
        }
        catch (SocketException ex)
        {
            Log.Warn($"Could not open UDP {port}/{port + 1}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Ends on Ctrl+C or "stop"; other local input is passed to the host controls when running a game server.</summary>
    /// <summary>
    /// --craft-export (0.5.4, your "World Craft should be able to open all worlds that are game types"): the world is made from the
    /// game folder as a server would make it, World Craft's catalog and land map are written into --editor-runtime, and the program
    /// ends. Its two UDP ports are free ones on 127.0.0.1, closed again at once; its characters are a throwaway file.
    /// </summary>
    private static int CraftExport(string dats, string? editorRuntime, string? worldCraft)
    {
        if (dats.Length == 0 || editorRuntime is null) { Log.Warn("--craft-export needs --dats GAME FOLDER and --editor-runtime DIR."); return 2; }
        WorldData world;
        try { world = WorldData.Load(dats); }
        catch (Exception ex) { Log.Warn($"Could not read the game data in {dats}: {ex.Message}"); return 1; }
        var data = Path.Combine(Path.GetTempPath(), "modac2-craft-export-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var characters = new CharacterStore(data);
            var port = FreeLoopbackPair();
            using var server = new GameServer(IPAddress.Loopback, port, "World Craft export", characters, world, false, false, editorRuntime, worldCraft);
            var done = server.FinishCraftExport();
            Log.Info(done ? $"World Craft export: the catalog and land map are in {Path.GetFullPath(editorRuntime)}." : "World Craft export: incomplete.");
            return done ? 0 : 1;
        }
        finally
        {
            foreach (var leftover in new[] { data, data + ".tmp" }) try { File.Delete(leftover); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A UDP port on 127.0.0.1 that is free, with the next one free too (the server's two).</summary>
    private static int FreeLoopbackPair()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var port = Random.Shared.Next(49152, 65000);
            try
            {
                using var a = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                using var b = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
                a.Bind(new IPEndPoint(IPAddress.Loopback, port)); b.Bind(new IPEndPoint(IPAddress.Loopback, port + 1));
                return port;
            }
            catch (System.Net.Sockets.SocketException) { }
        }
        throw new IOException("No free pair of UDP ports was found on 127.0.0.1.");
    }

    private static CancellationTokenSource StopOnRequest(Action<string>? hostCommand = null, bool stopOnInputClose = false)
    {
        var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        _ = Task.Run(() =>
            {
                // The launcher's pipe is UTF-8 regardless of the host console's code page.
                var input = Console.IsInputRedirected
                    ? new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false), detectEncodingFromByteOrderMarks: true)
                    : Console.In;
                while (input.ReadLine() is { } command)
                {
                    // A wrapper script may put a byte-order mark in front of the first line.
                    command = command.TrimStart('﻿').Trim();
                    if (command.Equals("stop", StringComparison.OrdinalIgnoreCase))
                    {
                        cancel.Cancel();
                        return;
                    }
                    try { hostCommand?.Invoke(command); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
                    { Log.Warn("Host command failed: " + ex.Message); }
                }
                if (stopOnInputClose) cancel.Cancel();
            });
        return cancel;
    }

    /// <summary>
    /// The two ends of the online-world bridge, which carries the game's UDP over a WebSocket so a Cloudflare quick
    /// tunnel can reach it. <c>--tunnel-host</c> sits in front of a running server; <c>--join</c> is the visiting player's end.
    /// </summary>
    private static int RunBridge(bool host, string join, int port, IPAddress address, int tunnelPort, int lanPort, string token,
        bool passwords, string data, string account, string password, bool changePassword = false, bool wan = false)
    {
        // "drop-sessions" on a host bridge's input cuts every player's WebSocket as a network failure would: a test aid (the player's bridge then comes back by itself).
        using var cancel = StopOnRequest(line => { if (host && line.Equals("drop-sessions", StringComparison.OrdinalIgnoreCase)) Log.Info($"Dropped {TunnelHost.DropAll()} session(s) (a test)."); });
        if (host)
        {
            if (!TunnelLink.IsValidToken(token))
            {
                Log.Warn("--tunnel-host needs --token with 16 to 64 letters, digits, - or _.");
                return 2;
            }
            var target = address.Equals(IPAddress.Any) ? IPAddress.Loopback : address;
            return new TunnelHost(tunnelPort, token, target, port, passwords, data, lanPort: lanPort, wanOpen: wan).RunAsync(cancel.Token).GetAwaiter().GetResult();
        }
        if (!TunnelLink.TryParse(join, out var endpoint, out var joinToken))
        {
            Log.Warn("The join link is not valid. It looks like wss://example.trycloudflare.com/b#token");
            return 2;
        }
        if (!TunnelLink.IsAllowedWorld(endpoint))
        {
            Log.Warn($"This edition joins only Kingsland at {TunnelLink.SiteHost} (or loopback for local tests).");
            return 2;
        }
        if (changePassword)
        {
            var problem = new TunnelClient(endpoint, joinToken, port, account, password)
                .ChangePasswordAsync(Environment.GetEnvironmentVariable("BRIDGE_NEW_PASSWORD") ?? "", cancel.Token).GetAwaiter().GetResult();
            Log.Info(problem is null ? "PASSWORD CHANGED" : "PASSWORD NOT CHANGED: " + problem);
            return problem is null ? 0 : 1;
        }
        return new TunnelClient(endpoint, joinToken, port, account, password).RunAsync(cancel.Token).GetAwaiter().GetResult();
    }
}
