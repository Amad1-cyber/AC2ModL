// SPDX-License-Identifier: AGPL-3.0-only
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The messenger on the host (2 December 2026, "build the messenger and friends list"): the Player opens a messenger session of its own on the bridge, signs in with the
/// account's password as for a game (BridgeAuth.MessengerAccount), and keeps the connection while its Messenger window is open, before the game is started and while it is
/// played. Over it go requests from the Player and the host's answers and pushes, each a bridge message [2][kind][JSON]:
/// <list type="bullet">
/// <item><see cref="BridgeAuth.MessengerRequest"/> {"id":n,"op":"contacts"|"add"|"remove"|"send"|"waiting"|"ack", ...}</item>
/// <item><see cref="BridgeAuth.MessengerReply"/> {"id":n,"ok":true|false,"error":"...", ...} (always one for each request)</item>
/// <item><see cref="BridgeAuth.MessengerPush"/> {"push":"message"|"presence", ...}: a message for this account, or a friend's state changing (online, ingame, offline).</item>
/// </list>
/// A friend is "online" while its Player holds a messenger session, and "ingame" while it is playing through the bridge (<paramref name="inGame"/>). Messages go to any account
/// of the world; the receiver's open sessions are pushed it at once and it waits in the store until the receiver's Player has it (ack), so one sent while the receiver is
/// out of the game, or not signed in at all, is there at its next sign-in.
/// </summary>
internal sealed class MessengerHost(MessengerStore store, Func<string, bool> accountExists, Func<string, bool> inGame)
{
    private sealed class Session(WebSocket socket, string account)
    {
        public WebSocket Socket { get; } = socket;
        public string Account { get; } = account;
        public SemaphoreSlim Sending { get; } = new(1, 1);
    }

    private const int MaxFrame = 8 * 1024;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Session>> _sessions = new(StringComparer.OrdinalIgnoreCase);

    public MessengerStore Store => store;

    /// <summary>"ingame", "online" or "offline".</summary>
    public string State(string account)
    {
        if (inGame(account)) return "ingame";
        lock (_gate) return _sessions.TryGetValue(account, out var list) && list.Count > 0 ? "online" : "offline";
    }

    public int Sessions { get { lock (_gate) return _sessions.Values.Sum(l => l.Count); } }

    private List<Session> SessionsOf(string account) { lock (_gate) return _sessions.TryGetValue(account, out var list) ? [.. list] : []; }

    private static async Task SendFrameAsync(Session session, byte kind, object body, CancellationToken cancel)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body);
        await session.Sending.WaitAsync(cancel);
        try
        {
            if (session.Socket.State == WebSocketState.Open) await BridgeAuth.SendAsync(session.Socket, kind, json, cancel);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException) { /* the session is ending */ }
        finally { session.Sending.Release(); }
    }

    private async Task PushAsync(string account, object push, CancellationToken cancel)
    {
        foreach (var session in SessionsOf(account)) await SendFrameAsync(session, BridgeAuth.MessengerPush, push, cancel);
    }

    private static object MessageBody(MessengerStore.Message m) => new { push = "message", id = m.Id, from = m.From, at = m.At.ToString("o"), text = m.Text };

    /// <summary>An account came or went (a messenger session opened or closed, a game started or ended): those who have it as a friend are told its state.</summary>
    public async Task PresenceChangedAsync(string account, CancellationToken cancel = default)
    {
        var state = State(account);
        foreach (var watcher in store.WhoHas(account)) await PushAsync(watcher, new { push = "presence", name = account, state }, cancel);
    }

    /// <summary>The whole messenger session of a signed-in account, until the Player closes it.</summary>
    public async Task RunAsync(WebSocket socket, string account, CancellationToken cancel)
    {
        var session = new Session(socket, account);
        lock (_gate)
        {
            if (!_sessions.TryGetValue(account, out var list)) _sessions[account] = list = new List<Session>();
            list.Add(session);
        }
        Log.Info($"'{account}' opened the messenger.");
        _ = PresenceChangedAsync(account, cancel);
        try
        {
            var buffer = new byte[MaxFrame];
            while (socket.State == WebSocketState.Open && !cancel.IsCancellationRequested)
            {
                var result = await TunnelFrames.ReceiveAsync(socket, buffer, cancel);
                if (result.MessageType == WebSocketMessageType.Close) break;
                if (result.Count < 3 || buffer[0] != BridgeAuth.Channel || buffer[1] != BridgeAuth.MessengerRequest) continue;
                await HandleAsync(session, Encoding.UTF8.GetString(buffer, 2, result.Count - 2), cancel);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException or OperationCanceledException or IOException or ObjectDisposedException) { /* the Player has gone */ }
        finally
        {
            lock (_gate)
            {
                if (_sessions.TryGetValue(account, out var list)) { list.Remove(session); if (list.Count == 0) _sessions.Remove(account); }
            }
            Log.Info($"'{account}' closed the messenger.");
            _ = PresenceChangedAsync(account);
            try { if (socket.State == WebSocketState.Open) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (Exception) { }
        }
    }

    private async Task HandleAsync(Session session, string text, CancellationToken cancel)
    {
        int id = 0;
        object Fail(string error) => new { id, ok = false, error };
        object reply;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            id = root.TryGetProperty("id", out var i) && i.TryGetInt32(out var number) ? number : 0;
            string Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var account = session.Account;
            switch (Text("op"))
            {
                case "contacts":
                    reply = new { id, ok = true, contacts = store.Contacts(account).Select(c => new { name = c, state = State(c) }).ToList() };
                    break;
                case "add":
                {
                    var (ok, error, note) = store.AddContact(account, Text("name"), accountExists);
                    if (!ok) { reply = Fail(error); break; }
                    var added = store.Contacts(account).Last();
                    if (note is not null) await PushAsync(added, MessageBody(note), cancel);
                    reply = new { id, ok = true, name = added, state = State(added) };
                    break;
                }
                case "remove":
                    reply = store.RemoveContact(account, Text("name")) ? new { id, ok = true } : Fail("That account is not on your friends list.");
                    break;
                case "send":
                {
                    var (ok, error, message) = store.Send(account, Text("to"), Text("text"), accountExists);
                    if (!ok || message is null) { reply = Fail(error); break; }
                    var to = Text("to").Trim();
                    var open = SessionsOf(to);
                    foreach (var other in open) await SendFrameAsync(other, BridgeAuth.MessengerPush, MessageBody(message), cancel);
                    reply = new { id, ok = true, delivered = open.Count > 0, state = State(to), at = message.At.ToString("o") };
                    break;
                }
                case "waiting":
                    reply = new { id, ok = true, messages = store.Waiting(account).Select(m => new { id = m.Id, from = m.From, at = m.At.ToString("o"), text = m.Text }).ToList() };
                    break;
                case "ack":
                {
                    var ids = root.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
                        ? list.EnumerateArray().Where(v => v.TryGetInt64(out _)).Select(v => v.GetInt64()).ToList() : [];
                    reply = new { id, ok = true, removed = store.Acknowledge(account, ids) };
                    break;
                }
                default: reply = Fail("The host does not know that request."); break;
            }
        }
        catch (JsonException) { reply = Fail("The request could not be read."); }
        await SendFrameAsync(session, BridgeAuth.MessengerReply, reply, cancel);
    }
}
