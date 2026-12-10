// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace MODAC2.Server;

internal sealed partial class TunnelClient
{
    /// <summary>
    /// Opens a messenger session (0.4.94, see MessengerHost.cs): the connection to the host, its greeting, and the password sign-in as for a game but with
    /// <see cref="BridgeAuth.MessengerAccount"/>; no game starts. The session, or in <c>Problem</c> why not (the host's own words for a wrong password).
    /// </summary>
    public async Task<(MessengerClient? Client, string? Problem)> OpenMessengerAsync(CancellationToken cancel)
    {
        if (account.Length == 0 || password.Length == 0) return (null, "Enter the account name and the password.");
        var (opened, failure, _) = await ConnectSocketAsync(cancel);
        if (opened is null) return (null, failure == 0 ? "Cancelled." : "Could not reach the world. Is it online?");
        try
        {
            if (await BridgeAuth.ReceiveAsync(opened, cancel) is not { Kind: BridgeAuth.Hello } hello || hello.Body.Length == 0)
            { opened.Dispose(); return (null, "The host did not greet this program."); }
            if ((hello.Body[0] & BridgeAuth.PasswordsRequired) == 0) { opened.Dispose(); return (null, "This world does not ask for passwords, so it has no messenger."); }
            if ((hello.Body[0] & BridgeAuth.MessengerSupported) == 0) { opened.Dispose(); return (null, "This host has not been updated for the messenger yet. Ask the host to update it."); }
            await BridgeAuth.SendAsync(opened, BridgeAuth.MessengerAccount, Encoding.UTF8.GetBytes(account), cancel);
            var challenge = ReadChallenge(await BridgeAuth.ReceiveAsync(opened, cancel));
            if (challenge.Problem is not null) { opened.Dispose(); return (null, challenge.Problem); }
            if (!challenge.Known) { opened.Dispose(); return (null, "The host did not answer the sign-in."); }
            await BridgeAuth.SendAsync(opened, BridgeAuth.Proof, AccountPasswords.Proof(password, challenge.Salt, challenge.Iterations, account, challenge.Nonce), cancel);
            if (await BridgeAuth.ReceiveAsync(opened, cancel) is not { Kind: BridgeAuth.Result } result) { opened.Dispose(); return (null, "The host did not answer the sign-in."); }
            if (result.Body.Length == 0 || result.Body[0] != BridgeAuth.SignedIn) { opened.Dispose(); return (null, Said(result.Body)); }
            return (new MessengerClient(opened), null);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            opened.Dispose();
            return (null, $"The connection to the world broke ({ex.Message}).");
        }
    }
}

/// <summary>
/// A signed-in messenger session as the Player holds it: requests go out and are answered by their number, pushes (a message, a friend's state) are raised as they come.
/// Events are raised on a pool thread; the Player marshals them to its window.
/// </summary>
internal sealed class MessengerClient : IDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _waiting = new();
    private int _next;
    private readonly Task _reading;

    /// <summary>A push from the host: {"push":"message","id","from","at","text"} or {"push":"presence","name","state"}.</summary>
    public event Action<JsonElement>? Pushed;
    /// <summary>The session ended (the host or the network closed it, or <see cref="Dispose"/>): why.</summary>
    public event Action<string>? Closed;

    internal MessengerClient(ClientWebSocket socket)
    {
        _socket = socket;
        _reading = Task.Run(ReadAsync);
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[16 * 1024];
        var reason = "The messenger was closed.";
        try
        {
            while (_socket.State == WebSocketState.Open && !_stop.IsCancellationRequested)
            {
                var result = await TunnelFrames.ReceiveAsync(_socket, buffer, _stop.Token);
                if (result.MessageType == WebSocketMessageType.Close) { reason = "The host closed the messenger."; break; }
                if (result.Count < 3 || buffer[0] != BridgeAuth.Channel) continue;
                JsonDocument document;
                try { document = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 2, result.Count - 2)); }
                catch (JsonException) { continue; }
                var root = document.RootElement.Clone();
                document.Dispose();
                if (buffer[1] == BridgeAuth.MessengerReply && root.TryGetProperty("id", out var id) && id.TryGetInt32(out var number) && _waiting.TryRemove(number, out var waiting))
                    waiting.TrySetResult(root);
                else if (buffer[1] == BridgeAuth.MessengerPush) { try { Pushed?.Invoke(root); } catch (Exception) { /* a listener's fault is not the session's */ } }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException or IOException or ObjectDisposedException or OperationCanceledException)
        { reason = _stop.IsCancellationRequested ? "The messenger was closed." : "The connection to the world was lost."; }
        foreach (var (_, waiting) in _waiting) waiting.TrySetException(new IOException(reason));
        _waiting.Clear();
        try { Closed?.Invoke(reason); } catch (Exception) { }
    }

    /// <summary>One request and the host's answer ({"id","ok":true,...} or {"ok":false,"error":"..."}); an IOException when the session ends first, a TimeoutException when the host is silent.</summary>
    public async Task<JsonElement> RequestAsync(string op, IReadOnlyDictionary<string, object?>? fields = null, TimeSpan? timeout = null)
    {
        var id = Interlocked.Increment(ref _next);
        var waiting = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = waiting;
        var body = new Dictionary<string, object?> { ["id"] = id, ["op"] = op };
        if (fields is not null) foreach (var (key, value) in fields) body[key] = value;
        await _sending.WaitAsync(_stop.Token);
        try { await BridgeAuth.SendAsync(_socket, BridgeAuth.MessengerRequest, JsonSerializer.SerializeToUtf8Bytes(body), _stop.Token); }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException) { _waiting.TryRemove(id, out _); throw new IOException("The messenger is not connected."); }
        finally { _sending.Release(); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(timeout ?? TimeSpan.FromSeconds(20));
        try { return await waiting.Task.WaitAsync(limit.Token); }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { _waiting.TryRemove(id, out _); throw new TimeoutException("The host did not answer."); }
    }

    /// <summary>Whether the session is still open.</summary>
    public bool Connected => _socket.State == WebSocketState.Open && !_stop.IsCancellationRequested;

    public void Dispose()
    {
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
        try { if (_socket.State == WebSocketState.Open) _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception) { }
        try { _reading.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _socket.Dispose();
    }
}
