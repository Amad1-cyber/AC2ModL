using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AC2ModL;

/// <summary>One line said in a room or whispered between two people.</summary>
internal sealed record LobbyLine(string Room, string From, string To, string Text, DateTime At)
{
    public bool IsWhisper => Room.Length == 0;
}

/// <summary>
/// The Legions lobby: chat rooms, whispers and a friends list, served by www.mod-ac2.net (wss://www.mod-ac2.net/legions/lobby, a Durable Object on
/// the site's Worker). It signs in with the same account name and password as the world; the password itself never leaves this PC, only a
/// PBKDF2 proof of it, which the service keeps (salted and hashed again) to recognise the account next time. Messages are JSON text frames
/// with a "t" field; see site\src\legions-lobby.ts for the other end.
/// </summary>
internal sealed class LobbyClient : IDisposable
{
    public const string Url = "wss://www.mod-ac2.net/legions/lobby";
    public const string StatusUrl = "https://www.mod-ac2.net/legions/lobby/status";

    public event Action<LobbyLine>? Line;                         // someone said or whispered something
    public event Action<string, IReadOnlyList<LobbyLine>>? Joined; // a room was entered: its name and recent lines
    public event Action<IReadOnlyList<string>>? OnlineChanged;     // everyone online now
    public event Action<IReadOnlyList<string>>? FriendsChanged;    // this account's friends
    public event Action<string>? Notice;                           // a message from the service itself
    public event Action<string>? Disconnected;                     // the connection ended (the reason)

    public string Name { get; private set; } = "";
    public string Room { get; private set; } = "lobby";
    public IReadOnlyList<string> Rooms { get; private set; } = ["lobby", "trade", "help"];
    public IReadOnlyList<string> Friends { get; private set; } = [];
    public IReadOnlyList<string> Online { get; private set; } = [];
    public bool Connected => _socket is { State: WebSocketState.Open };

    private ClientWebSocket? _socket;
    private CancellationTokenSource? _stop;
    private readonly SemaphoreSlim _send = new(1, 1);

    /// <summary>The proof of the password the service stores: PBKDF2 over the password with the account name as salt.</summary>
    public static string Proof(string account, string password) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password),
            Encoding.UTF8.GetBytes("ac2modl-lobby:" + account.ToLowerInvariant()), 100_000, HashAlgorithmName.SHA256, 32)).ToLowerInvariant();

    /// <summary>Connects and signs in. Null on success; otherwise the reason (wrong password for the name, no connection, ...).</summary>
    public async Task<string?> ConnectAsync(string account, string password, CancellationToken cancel = default)
    {
        Close();
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("User-Agent", "AC2ModL/" + AppInfo.Version);
        var stop = new CancellationTokenSource();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await socket.ConnectAsync(new Uri(Url), timeout.Token);
            _socket = socket; _stop = stop;
            var proof = await Task.Run(() => Proof(account, password), cancel);
            await SendAsync(new { t = "hello", name = account, proof, version = AppInfo.Version });

            var ready = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() => ReadLoopAsync(socket, ready, stop.Token), CancellationToken.None);
            var finished = await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(15), cancel));
            if (finished != ready.Task) { Close(); return "The lobby did not answer in time."; }
            var failure = await ready.Task;
            if (failure is not null) Close();
            return failure;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidOperationException)
        {
            Close();
            return ex is WebSocketException ? "The lobby is not reachable right now (the site may not have it yet, or there is no connection)." : "Cancelled.";
        }
    }

    private async Task ReadLoopAsync(ClientWebSocket socket, TaskCompletionSource<string?> ready, CancellationToken stop)
    {
        var buffer = new byte[16 * 1024];
        var reason = "The lobby connection ended.";
        try
        {
            while (!stop.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, stop);
                    if (result.MessageType == WebSocketMessageType.Close) { reason = socket.CloseStatusDescription is { Length: > 0 } d ? d : reason; goto done; }
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage && message.Length < 256 * 1024);
                Handle(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length), ready);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { if (stop.IsCancellationRequested) return; }
        done:
        // A refusal before the welcome is reported by ConnectAsync's return value; only a connection that was up can "disconnect".
        var established = ready.Task.IsCompletedSuccessfully && ready.Task.Result is null;
        ready.TrySetResult(reason);
        if (!stop.IsCancellationRequested) { Close(); if (established) Disconnected?.Invoke(reason); }
    }

    private void Handle(string json, TaskCompletionSource<string?> ready)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            switch (root.GetProperty("t").GetString())
            {
                case "welcome":
                    Name = Text(root, "name");
                    Rooms = Strings(root, "rooms") is { Count: > 0 } rooms ? rooms : Rooms;
                    Friends = Strings(root, "friends");
                    Online = Strings(root, "online");
                    ready.TrySetResult(null);
                    FriendsChanged?.Invoke(Friends); OnlineChanged?.Invoke(Online);
                    if (root.TryGetProperty("inbox", out var inbox) && inbox.ValueKind == JsonValueKind.Array)
                        foreach (var item in inbox.EnumerateArray()) Line?.Invoke(ReadLine(item, whisper: true));
                    break;
                case "online": Online = Strings(root, "users"); OnlineChanged?.Invoke(Online); break;
                case "friends": Friends = Strings(root, "list"); FriendsChanged?.Invoke(Friends); break;
                case "joined":
                    Room = Text(root, "room");
                    Joined?.Invoke(Room, root.TryGetProperty("history", out var h) && h.ValueKind == JsonValueKind.Array
                        ? h.EnumerateArray().Select(x => ReadLine(x, whisper: false)).ToList() : []);
                    break;
                case "say": Line?.Invoke(ReadLine(root, whisper: false)); break;
                case "whisper": Line?.Invoke(ReadLine(root, whisper: true)); break;
                case "notice": Notice?.Invoke(Text(root, "text")); break;
                case "error":
                    ready.TrySetResult(Text(root, "text"));
                    Notice?.Invoke(Text(root, "text"));
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { /* a frame this version does not understand */ }
    }

    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static List<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : [];

    private static LobbyLine ReadLine(JsonElement e, bool whisper)
    {
        var at = e.TryGetProperty("at", out var a) && a.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.Now;
        return new LobbyLine(whisper ? "" : Text(e, "room"), Text(e, "from"), Text(e, "to"), Text(e, "text"), at);
    }

    private async Task SendAsync(object frame)
    {
        if (_socket is not { State: WebSocketState.Open } socket) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(frame);
        await _send.WaitAsync();
        try { await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException) { /* the read loop reports the drop */ }
        finally { _send.Release(); }
    }

    public Task SayAsync(string text) => SendAsync(new { t = "say", room = Room, text });
    public Task WhisperAsync(string to, string text) => SendAsync(new { t = "whisper", to, text });
    public Task JoinAsync(string room) => SendAsync(new { t = "join", room });
    public Task AddFriendAsync(string name) => SendAsync(new { t = "friend", op = "add", name });
    public Task RemoveFriendAsync(string name) => SendAsync(new { t = "friend", op = "remove", name });

    /// <summary>How many people are in the lobby right now; null when the site cannot be asked.</summary>
    public static async Task<int?> AskCountAsync(CancellationToken cancel = default)
    {
        var text = await Downloader.GetTextAsync(StatusUrl, cancel);
        if (text is null) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.TryGetProperty("online", out var n) && n.TryGetInt32(out var count) ? count : null;
        }
        catch (JsonException) { return null; }
    }

    public void Close()
    {
        var stop = _stop; var socket = _socket;
        _stop = null; _socket = null;
        try { stop?.Cancel(); } catch (ObjectDisposedException) { }
        try { socket?.Abort(); socket?.Dispose(); } catch (Exception) { }
        stop?.Dispose();
        Online = []; Friends = [];
    }

    public void Dispose() => Close();
}
