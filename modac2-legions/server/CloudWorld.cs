using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MODAC2.Online;

namespace MODAC2.Server;

/// <summary>
/// The world in a Cloudflare Container (<c>--cloud</c>; see <c>cloud/README.md</c>). One process runs the game server on the
/// container's loopback and its online bridge on <see cref="BridgePort"/> for the Worker in front of it, with passwords on.
/// The container's disk does not survive a restart, so the saved world files are fetched at start from
/// <c>SAVE_URL</c> (the Worker answers requests to <c>http://saves.internal/</c> from the world's own storage) and sent back
/// whenever they change, every <see cref="SyncSeconds"/> seconds and at shutdown. If the saves cannot be fetched at start,
/// nothing is ever sent back, so a world that could not read its saves never overwrites them.
/// Settings come from the environment: <c>JOIN_TOKEN</c> (required), <c>ADMIN_TOKEN</c> (the host's commands, sent to
/// <c>POST /h</c>), <c>SAVE_URL</c>, <c>PORT</c>.
/// </summary>
internal static class CloudWorld
{
    public const int GamePort = 9000;
    public const int SyncSeconds = 30;
    private static string SeedFolder => Environment.GetEnvironmentVariable("SEED_DIR") is { Length: > 0 } s ? s : "/seed";
    public static readonly string[] Kept = ["characters.json", "accounts.json", "bans.json", "world-objectives.json", "kingdom-territories.json", "social.json"];
    private static int BridgePort => int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var p) && p is > 0 and < 65536 ? p : 8080;

    public static int Run(string dats, string data, string name, bool verbose)
    {
        var token = Environment.GetEnvironmentVariable("JOIN_TOKEN") ?? "";
        var admin = Environment.GetEnvironmentVariable("ADMIN_TOKEN") ?? "";
        var publicAddress = Environment.GetEnvironmentVariable("PUBLIC_ADDRESS");
        var saveUrl = Environment.GetEnvironmentVariable("SAVE_URL") is { Length: > 0 } u ? u.TrimEnd('/') + "/" : "http://saves.internal/";
        if (!TunnelLink.IsValidToken(token)) { Log.Warn("--cloud needs JOIN_TOKEN: 16 to 64 letters, digits, - or _."); return 2; }
        if (admin.Length is > 0 and < 16) { Log.Warn("ADMIN_TOKEN must have at least 16 characters (or be left out)."); return 2; }
        var folder = Path.GetDirectoryName(Path.GetFullPath(data))!;
        Directory.CreateDirectory(folder);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var sync = new SaveSync(http, saveUrl, folder);
        // Playing in a world that cannot keep its progress would lose it: stop, and Cloudflare starts the world again on the
        // next visit.
        if (!sync.Restore()) return 1;

        CharacterStore characters;
        try { characters = new CharacterStore(data); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log.Warn($"Could not read {data}: {ex.Message}");
            return 1;
        }
        Log.Info($"{characters.Count} saved character(s).");
        WorldData world;
        try { world = WorldData.Load(dats); }
        catch (Exception ex) { Log.Warn($"Could not read the game data in {dats}: {ex.Message}"); return 1; }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        // Cloudflare stops a container with SIGTERM: save, send the saves, then end.
        using var stopping = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; cancel.Cancel(); });
        try
        {
            using var server = new GameServer(IPAddress.Loopback, GamePort, name, characters, world, verbose, devCommands: false)
            {
                PublicAddress = publicAddress is { Length: > 0 and <= 64 } && Uri.CheckHostName(publicAddress) == UriHostNameType.Dns
                    ? publicAddress : null,
            };
            var bridge = new TunnelHost(BridgePort, token, IPAddress.Loopback, GamePort, passwords: true, dataPath: data, bind: "*",
                admin: admin.Length > 0 ? (admin, command => Log.Capture(() => server.ExecuteHostCommand(command))) : null);
            var bridgeTask = bridge.RunAsync(cancel.Token);
            var syncTask = Task.Run(async () =>
            {
                while (!cancel.IsCancellationRequested)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(SyncSeconds), cancel.Token); } catch (OperationCanceledException) { break; }
                    sync.Send();
                }
            });
            Log.Info($"World '{name}' is up in the cloud: the bridge listens on port {BridgePort} (passwords on" +
                     (admin.Length > 0 ? ", host commands at /h" : "") + $"), the game server on 127.0.0.1 UDP {GamePort} and {GamePort + 1}.");
            server.Run(cancel.Token);
            try { bridgeTask.Wait(TimeSpan.FromSeconds(5)); syncTask.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        }
        catch (SocketException ex)
        {
            Log.Warn($"Could not open UDP {GamePort}/{GamePort + 1}: {ex.Message}");
            return 1;
        }
        // The server saved everything as it stopped (Dispose); send the final state.
        if (!sync.Send())
        {
            Log.Warn("The world stopped before all its latest saves could be confirmed in storage.");
            return 1;
        }
        Log.Info("The world stopped; its saves were sent.");
        return 0;
    }

    /// <summary>Fetches the kept files at start and sends those that changed since they were last sent.</summary>
    internal sealed class SaveSync(HttpClient http, string baseUrl, string folder)
    {
        private readonly Dictionary<string, string> _sent = new();
        private readonly object _sendGate = new();
        private bool _restored;

        public bool CanSend => _restored;

        /// <summary>False when a save could not be fetched: nothing is sent afterwards, so the kept saves are never overwritten.</summary>
        public bool Restore()
        {
            foreach (var file in Kept)
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var response = http.GetAsync(baseUrl + file).GetAwaiter().GetResult();
                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            // The first start: the host's own saved characters may have come with the image.
                            var seed = Path.Combine(SeedFolder, file);
                            if (File.Exists(seed)) { File.Copy(seed, Path.Combine(folder, file), overwrite: true); Log.Info($"Saves: no {file} yet; started from the one that came with the world ({new FileInfo(seed).Length} bytes)."); }
                            else Log.Info($"Saves: no {file} yet (a new world).");
                            break;
                        }
                        response.EnsureSuccessStatusCode();
                        var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        File.WriteAllBytes(Path.Combine(folder, file), bytes);
                        _sent[file] = Convert.ToHexString(SHA256.HashData(bytes));
                        Log.Info($"Saves: restored {file} ({bytes.Length} bytes).");
                        break;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
                    {
                        if (attempt < 5) { Thread.Sleep(2000 * attempt); continue; }
                        Log.Warn($"Saves: could not fetch {file} ({ex.Message}). The world does not start, so the saves already kept are not overwritten.");
                        return false;
                    }
                }
            }
            _restored = true;
            return true;
        }

        public bool Send()
        {
            // A timed-out wait for the periodic task must not let its older writes race the final save at shutdown.
            lock (_sendGate) return SendFiles();
        }

        private bool SendFiles()
        {
            if (!_restored) return false;
            var complete = true;
            foreach (var file in Kept)
            {
                var path = Path.Combine(folder, file);
                byte[] bytes;
                try { if (!File.Exists(path)) continue; bytes = File.ReadAllBytes(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Saves: could not read {file} for upload ({ex.Message}).");
                    complete = false;
                    continue;
                }
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                if (_sent.TryGetValue(file, out var last) && last == hash) continue;
                try
                {
                    using var response = http.PutAsync(baseUrl + file, new ByteArrayContent(bytes)).GetAwaiter().GetResult();
                    response.EnsureSuccessStatusCode();
                    _sent[file] = hash;
                    Log.Info($"Saves: sent {file} ({bytes.Length} bytes).");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    Log.Warn($"Saves: could not send {file} ({ex.Message}); trying again in {SyncSeconds} s.");
                    complete = false;
                }
            }
            return complete;
        }
    }
}
