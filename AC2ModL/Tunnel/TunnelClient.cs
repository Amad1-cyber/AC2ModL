using System.Net.Http;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using MODAC2.Online;

namespace MODAC2.Server;

/// <summary>
/// The joining player's end of the bridge: listens on 127.0.0.1 UDP <paramref name="localPort"/> and +1 (where the game
/// is pointed) and carries those datagrams to the host over a WebSocket. See <see cref="TunnelHost"/> for the framing and
/// <see cref="BridgeAuth"/> for the sign-in, which happens before the game is pointed here.
/// </summary>
internal sealed partial class TunnelClient(Uri endpoint, string token, int localPort, string account = "", string password = "", bool lan = true, bool allowNewAccount = true)
{
    /// <summary>How long to wait for the host's greeting; a host before 0.4.22 sends none.</summary>
    private static readonly TimeSpan HelloWait = TimeSpan.FromSeconds(8);

    /// <summary>How the connection runs now: "LAN" (directly, on the host's own network) or "Internet" (through www.mod-ac2.net); "" before it is open.</summary>
    public string Route { get; private set; } = "";

    /// <summary>
    /// The latency meter (Networking grade 3): the round trip of the bridge's ping, in milliseconds, smoothed, and the route it ran on; raised
    /// at every answer (the Player shows it in the game window's caption), and written to the log every half minute.
    /// </summary>
    public static event Action<int, string>? LatencyChanged;
    private double _smoothed = -1, _peak; private int _answers; private DateTime _nextReport = DateTime.MinValue, _nextTag = DateTime.MinValue;

    private void NoteLatency(double milliseconds)
    {
        _smoothed = _smoothed < 0 ? milliseconds : _smoothed * 0.8 + milliseconds * 0.2;
        _peak = Math.Max(_peak, milliseconds); _answers++;
        LatencyChanged?.Invoke((int)Math.Round(_smoothed), Route);
        if (DateTime.UtcNow >= _nextTag) { _nextTag = DateTime.UtcNow.AddSeconds(5); Log.Info($"[latency] {(int)Math.Round(_smoothed)} {Route}"); }
        if (DateTime.UtcNow < _nextReport) return;
        _nextReport = DateTime.UtcNow.AddSeconds(30);
        Log.Info($"Latency {_smoothed:0} ms to the world{(Route == "LAN" ? " (directly on your network)" : "")}; the slowest answer of the last {_answers} was {_peak:0} ms.");
        _peak = 0; _answers = 0;
    }

    /// <summary>Why the last connection was not made, as the log gave it (REGISTER, which watches no log, returns it).</summary>
    private string? _unreached;

    /// <summary>
    /// A private world that did not answer at its address (and was not found on this network): most often its world is not started, or its
    /// tool was closed (the 10 December log: 10.0.0.63:9450 "Unable to connect" after the host's world had stopped). A public address also needs
    /// its port forwarded; a private (LAN) one does not.
    /// </summary>
    private string NothingAnswered(string why)
    {
        var text = $"Nothing answered at {endpoint.Authority} ({why}). Is the world started in Legions Server Tool, with the tool still open?";
        var lanAddress = IPAddress.TryParse(endpoint.Host.Trim('[', ']'), out var ip) && LanDiscovery.IsPrivate(ip);
        return endpoint.Scheme == "ws" && !lanAddress
            ? text + " Players outside the host's network also need that port forwarded to the host PC (the tool's guide shows how)."
            : text;
    }

    private ClientWebSocket NewSocket()
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(TunnelLink.SubprotocolPrefix + token);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        return socket;
    }

    /// <summary>
    /// Opens the WebSocket: directly to the host when it is on this network (a broadcast asks, LanDiscovery.cs), else through www.mod-ac2.net.
    /// The socket, or null with the reason code (0: cancelled, 1: could not reach the world).
    /// </summary>
    private async Task<(ClientWebSocket? Socket, int Code, string Route)> ConnectSocketAsync(CancellationToken cancel)
    {
        // A private world (any address but the site's) is asked for on this network too, whatever address was typed: from the host's own PC or
        // network its public address usually goes nowhere (most routers do not loop a connection to their own public address back inside; the
        // 10 December log: its own public address and port "Unable to connect" from the host's own PC while its world was up), and the broadcast finds it.
        var site = endpoint.Host.Equals(TunnelLink.SiteHost, StringComparison.OrdinalIgnoreCase);
        if (lan && await LanDiscovery.FindAsync(token, TimeSpan.FromMilliseconds(700), cancel) is { } near)
        {
            var direct = NewSocket();
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                limit.CancelAfter(TimeSpan.FromSeconds(4));
                await direct.ConnectAsync(near, limit.Token);
                Log.Info($"[progress:transport] Direct connection on your network established ({near.Host}).");
                if (!site) Log.Info($"Found the world on your network at {near.Authority}; joining it there directly.");
                return (direct, 0, "LAN");
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or HttpRequestException or IOException)
            {
                direct.Dispose();
                if (cancel.IsCancellationRequested) return (null, 0, "");
                Log.Info($"The host on your network did not take the connection ({ex.GetType().Name}); joining through {(site ? TunnelLink.SiteHost : endpoint.Authority)}.");
            }
        }
        // Three tries (Networking grade 3): a connection that fails once on a busy or wandering network (Wi-Fi, a tunnel reconnecting) usually works the next
        // second. A refusal (the wrong token) is final at once.
        for (var attempt = 1; ; attempt++)
        {
            var socket = NewSocket();
            try
            {
                await socket.ConnectAsync(endpoint, cancel);
                Log.Info(endpoint.Scheme == "wss" ? "[progress:transport] Encrypted world connection established." : $"[progress:transport] Direct world connection established ({endpoint.Host}).");
                return (socket, 0, endpoint.Scheme == "wss" ? "Internet" : "LAN");
            }
            catch (OperationCanceledException) { socket.Dispose(); return (null, 0, ""); }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException)
            {
                socket.Dispose();
                var refused = ex.Message.Contains("403");
                if (refused || attempt == 3)
                {
                    _unreached = site
                        ? refused ? "The host refused the connection. Is the join link complete and current?" : $"Could not reach the online world: {ex.Message}"
                        : refused ? $"The world at {endpoint.Authority} turned the connection away: check the world's code with its host."
                        : NothingAnswered(ex.Message);
                    Log.Warn(_unreached);
                    return (null, 1, "");
                }
                Log.Info($"{(site ? "The online world" : $"The world at {endpoint.Authority}")} did not answer yet ({ex.Message}); trying again.");
                try { await Task.Delay(TimeSpan.FromSeconds(attempt * 1.5), cancel); }
                catch (OperationCanceledException) { return (null, 0, ""); }
            }
        }
    }

    /// <summary>A connection made and signed in, ready to carry the game's datagrams (or why it could not be: 0 cancelled, 1 not reached, 2 closed by the host, 3 sign-in refused).</summary>
    private sealed record Link(ClientWebSocket? Socket, Task<WebSocketReceiveResult>? Pending, byte[] Buffer, string Route, int Code);

    /// <summary>How long a lost connection is tried again before the game is let go (the host keeps the game's place a little longer than this).</summary>
    private static readonly TimeSpan ReconnectWindow = TimeSpan.FromSeconds(30);

    /// <summary>The whole way in: the WebSocket (on this network or through the site), the host's greeting and the password sign-in.</summary>
    private async Task<Link> EstablishAsync(CancellationToken cancel)
    {
        var (connected, failure, route) = await ConnectSocketAsync(cancel);
        if (connected is null) return new(null, null, [], "", failure);
        var buffer = new byte[TunnelLink.MaxDatagram + 1];
        // The first read is not cancelled when the greeting is late (that would end the connection); it is handed on.
        Task<WebSocketReceiveResult>? pending = TunnelFrames.ReceiveAsync(connected, buffer, cancel);
        if (await Task.WhenAny(pending, Task.Delay(HelloWait, cancel)) == pending)
        {
            var first = await pending;
            pending = null;
            if (first.MessageType == WebSocketMessageType.Close)
            {
                Log.Warn("The host closed the connection.");
                connected.Dispose();
                return new(null, null, [], route, 2);
            }
            if (first.EndOfMessage && first.Count >= 3 && buffer[0] == BridgeAuth.Channel && buffer[1] == BridgeAuth.Hello &&
                (buffer[2] & BridgeAuth.PasswordsRequired) != 0)
            {
                if (await SignInAsync(connected, cancel) is { } refusal)
                {
                    Log.Warn(refusal);
                    try { await connected.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (Exception) { }
                    connected.Dispose();
                    return new(null, null, [], route, 3);
                }
            }
        }
        else if (cancel.IsCancellationRequested) { connected.Dispose(); return new(null, null, [], route, 0); }
        else Log.Info("The host did not greet this bridge (an older MOD-AC2S), so no password was asked for.");
        return new(connected, pending, buffer, route, 0);
    }

    public async Task<int> RunAsync(CancellationToken cancel)
    {
        UdpClient logon, game;
        try
        {
            logon = Bind(localPort);
            try { game = Bind(localPort + 1); }
            catch (SocketException) { logon.Dispose(); throw; }
        }
        catch (SocketException ex)
        {
            Log.Warn($"Could not open UDP {localPort} and {localPort + 1} on 127.0.0.1: {ex.Message}");
            return 1;
        }

        using (logon)
        using (game)
        {
            var link = await EstablishAsync(cancel);
            if (link.Socket is null) return link.Code;

            using var visit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            Log.Info($"{TunnelLink.JoinedText} Point the game at 127.0.0.1, UDP {localPort}.");
            var peers = new IPEndPoint?[2];
            var sendLock = new SemaphoreSlim(1, 1);
            WebSocket? live = link.Socket; // where the game's datagrams go now; null while the connection is being made again

            // The game's side lasts the whole visit; its datagrams go to the live connection and, while there is none, are dropped (the game sends them again).
            async Task FromGame(UdpClient udp, byte channel)
            {
                while (!visit.IsCancellationRequested)
                {
                    var received = await udp.ReceiveAsync(visit.Token);
                    if (received.Buffer.Length is 0 || received.Buffer.Length > TunnelLink.MaxDatagram) continue;
                    peers[channel] = received.RemoteEndPoint;
                    if (live is not { State: WebSocketState.Open } socket) continue;
                    var message = new byte[received.Buffer.Length + 1];
                    message[0] = channel;
                    received.Buffer.CopyTo(message, 1);
                    try
                    {
                        await sendLock.WaitAsync(visit.Token);
                        try { await socket.SendAsync(message, WebSocketMessageType.Binary, true, visit.Token); }
                        finally { sendLock.Release(); }
                    }
                    catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException) { /* the connection broke under it: the host side notices and joins again */ }
                }
            }
            var gamePumps = new[] { Task.Run(() => FromGame(logon, 0), visit.Token), Task.Run(() => FromGame(game, 1), visit.Token) };

            var code = 2;
            try
            {
                while (true)
                {
                    Route = link.Route;
                    await RunConnectionAsync(link.Socket!, link.Pending, link.Buffer, logon, game, peers, sendLock, visit.Token);
                    live = null;
                    link.Socket!.Dispose();
                    if (cancel.IsCancellationRequested) { code = 0; break; }
                    // Lost: the network wandered, or the tunnel did. The host keeps the game's place for a while; come back to it by the same way in.
                    Log.Info($"The connection to the world was lost; joining again (the game keeps its place for {ReconnectWindow.TotalSeconds:0} seconds).");
                    var until = DateTime.UtcNow + ReconnectWindow;
                    link = new(null, null, [], "", 1);
                    for (var attempt = 1; DateTime.UtcNow < until && !cancel.IsCancellationRequested; attempt++)
                    {
                        link = await EstablishAsync(cancel);
                        if (link.Socket is not null || link.Code is 0 or 3) break; // joined, cancelled, or turned away (the password, a ban): trying again helps nothing
                        try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(attempt, 3)), cancel); } catch (OperationCanceledException) { break; }
                    }
                    if (link.Socket is null) { code = cancel.IsCancellationRequested ? 0 : 2; if (code == 2) Log.Warn("The host closed the connection."); break; }
                    live = link.Socket;
                    _smoothed = -1;
                    Log.Info("Joined the world again; the game goes on.");
                }
            }
            finally
            {
                visit.Cancel();
                try { await Task.WhenAll(gamePumps); } catch (Exception) { /* the pumps end by cancellation */ }
                live = null;
            }
            return code;
        }
    }

    /// <summary>
    /// One connection's life: the host's datagrams to the game, the latency meter, and a watchdog; it returns when the socket ends (closed, broken, or
    /// silent for ten seconds after the host had answered the meter, which only a host of Networking grade 3 does).
    /// </summary>
    private async Task RunConnectionAsync(WebSocket socket, Task<WebSocketReceiveResult>? pending, byte[] buffer, UdpClient logon, UdpClient game,
        IPEndPoint?[] peers, SemaphoreSlim sendLock, CancellationToken cancel)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var lastHeard = Stopwatch.GetTimestamp(); var answered = false;

        async Task FromHost()
        {
            var waiting = pending;
            while (socket.State == WebSocketState.Open)
            {
                var result = waiting is not null ? await waiting : await TunnelFrames.ReceiveAsync(socket, buffer, linked.Token);
                waiting = null;
                lastHeard = Stopwatch.GetTimestamp();
                if (result.MessageType == WebSocketMessageType.Close) break;
                // The host's answer to the latency meter's ping: the same bytes back, so the round trip is the time since they were sent.
                if (result.EndOfMessage && result.Count == 10 && buffer[0] == BridgeAuth.Channel && buffer[1] == BridgeAuth.Pong)
                {
                    answered = true;
                    NoteLatency((Stopwatch.GetTimestamp() - BitConverter.ToInt64(buffer, 2)) * 1000.0 / Stopwatch.Frequency);
                    continue;
                }
                if (!result.EndOfMessage || result.Count < 2 || buffer[0] > 1 || peers[buffer[0]] is not { } peer) continue;
                await (buffer[0] == 0 ? logon : game).SendAsync(buffer.AsMemory(1, result.Count - 1), peer, linked.Token);
            }
        }

        // The latency meter: a ping every two seconds (a host before Networking grade 3 drops it, and the meter stays quiet).
        async Task Pinger()
        {
            var ping = new byte[10];
            ping[0] = BridgeAuth.Channel; ping[1] = BridgeAuth.Ping;
            while (!linked.IsCancellationRequested)
            {
                BitConverter.TryWriteBytes(ping.AsSpan(2), Stopwatch.GetTimestamp());
                await sendLock.WaitAsync(linked.Token);
                try { await socket.SendAsync(ping, WebSocketMessageType.Binary, true, linked.Token); }
                finally { sendLock.Release(); }
                await Task.Delay(2000, linked.Token);
            }
        }

        // A link that stopped answering without closing (a sleeping router, a tunnel that restarted) is cut here, so it can be made again.
        async Task Watchdog()
        {
            while (!linked.IsCancellationRequested)
            {
                await Task.Delay(1000, linked.Token);
                if (answered && (Stopwatch.GetTimestamp() - lastHeard) / (double)Stopwatch.Frequency > 10)
                {
                    Log.Info("The world has not answered for ten seconds.");
                    try { socket.Abort(); } catch (Exception) { }
                    return;
                }
            }
        }

        var pumps = new[] { Task.Run(FromHost, linked.Token), Task.Run(Pinger, linked.Token), Task.Run(Watchdog, linked.Token) };
        try { await Task.WhenAny(pumps); }
        finally
        {
            linked.Cancel();
            try { await Task.WhenAll(pumps); } catch (Exception) { /* the pumps end by cancellation or a closed socket */ }
        }
    }

    /// <summary>
    /// Changes the account's password on the host (account grade 3): signs in with the current one, as a join does, and sets <paramref name="newPassword"/>.
    /// No game starts and the world is not entered. Null when changed, else what went wrong (the host's own words for a wrong password or a lock).
    /// </summary>
    public async Task<string?> ChangePasswordAsync(string newPassword, CancellationToken cancel)
    {
        if (account.Length == 0 || password.Length == 0) return "Enter the account name and the current password.";
        if (newPassword.Length is < AccountPasswords.MinLength or > AccountPasswords.MaxLength)
            return $"Choose a password of {AccountPasswords.MinLength} to {AccountPasswords.MaxLength} characters.";
        var (opened, failure, route) = await ConnectSocketAsync(cancel);
        if (opened is null) return failure == 0 ? "Cancelled." : _unreached ?? "Could not reach the world. Is it online?";
        using var socket = opened;
        try
        {
            if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Hello } hello || hello.Body.Length == 0)
                return "The host did not greet this program.";
            if ((hello.Body[0] & BridgeAuth.PasswordsRequired) == 0) return "This world does not ask for passwords, so there is none to change.";
            if ((hello.Body[0] & BridgeAuth.PasswordChange) == 0)
                return "This host has not been updated to change passwords yet. Ask the host to update it, or to do a Password reset for you.";
            await BridgeAuth.SendAsync(socket, BridgeAuth.ChangeAccount, Encoding.UTF8.GetBytes(account), cancel);
            // The current password, proved as at any sign-in ...
            var old = ReadChallenge(await BridgeAuth.ReceiveAsync(socket, cancel));
            if (old.Problem is not null) return old.Problem;
            if (!old.Known) return "The host did not answer the sign-in.";
            await BridgeAuth.SendAsync(socket, BridgeAuth.Proof, AccountPasswords.Proof(password, old.Salt, old.Iterations, account, old.Nonce), cancel);
            // ... then the new one, chosen as a new account's is (a refusal of the old password arrives here instead, as a result).
            var fresh = ReadChallenge(await BridgeAuth.ReceiveAsync(socket, cancel));
            if (fresh.Problem is not null) return fresh.Problem;
            if (fresh.Known) return "The host did not answer the new password.";
            await BridgeAuth.SendAsync(socket, BridgeAuth.Claim, AccountPasswords.StoredKeyOf(AccountPasswords.ClientKey(newPassword, fresh.Salt, fresh.Iterations)), cancel);
            if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Result } result) return "The host did not answer the new password.";
            if (result.Body.Length == 0 || result.Body[0] != BridgeAuth.SignedIn) return Said(result.Body);
            Log.Info($"{Encoding.UTF8.GetString(result.Body, 1, result.Body.Length - 1)} ({route})");
            return null;
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException)
        { return $"The connection to the world broke ({ex.Message}). Nothing was changed unless the host said so."; }
        finally
        {
            if (socket.State == WebSocketState.Open)
                try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (Exception) { }
        }
    }

    /// <summary>
    /// A new player's registration (AC2ModL's REGISTER): the account is asked for as at a join, but only to create it. When the host says the name already has
    /// a password it is taken and no password is tried (the host does log the unanswered challenge as one failed sign-in, as for any join that is dropped
    /// there); otherwise <c>password</c> becomes the account's password, as at a first join. No game starts and the world is not entered. Null when
    /// registered, else what went wrong (the host's own words for a refusal).
    /// </summary>
    public async Task<string?> RegisterAsync(CancellationToken cancel)
    {
        if (account.Length == 0) return "Enter an account name.";
        if (password.Length is < AccountPasswords.MinLength or > AccountPasswords.MaxLength)
            return $"Choose a code of {AccountPasswords.MinLength} to {AccountPasswords.MaxLength} characters.";
        var (opened, failure, route) = await ConnectSocketAsync(cancel);
        if (opened is null) return failure == 0 ? "Cancelled." : _unreached ?? "Could not reach the world. Is it online?";
        using var socket = opened;
        try
        {
            if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Hello } hello || hello.Body.Length == 0)
                return "The host did not greet this program.";
            if ((hello.Body[0] & BridgeAuth.PasswordsRequired) == 0) return "This world does not ask for accounts, so there is nothing to register.";
            await BridgeAuth.SendAsync(socket, BridgeAuth.Account, Encoding.UTF8.GetBytes(account), cancel);
            var challenge = ReadChallenge(await BridgeAuth.ReceiveAsync(socket, cancel));
            if (challenge.Problem is not null)
                return challenge.Problem.Contains("already has characters", StringComparison.Ordinal)
                    ? $"The account name '{account}' is already used on this world. Choose another name."
                    : challenge.Problem;
            if (challenge.Known) return $"The account name '{account}' is already taken. Choose another name, or sign in if it is yours.";
            await BridgeAuth.SendAsync(socket, BridgeAuth.Claim, AccountPasswords.StoredKeyOf(AccountPasswords.ClientKey(password, challenge.Salt, challenge.Iterations)), cancel);
            if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Result } result) return "The host did not answer the registration.";
            if (result.Body.Length == 0 || result.Body[0] != BridgeAuth.SignedIn) return Said(result.Body);
            Log.Info($"{Encoding.UTF8.GetString(result.Body, 1, result.Body.Length - 1)} ({route})");
            return null;
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException)
        { return $"The connection to the world broke ({ex.Message}). The account may not have been created."; }
        finally
        {
            if (socket.State == WebSocketState.Open)
                try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (Exception) { }
        }
    }

    /// <summary>A challenge's parts, or in <c>Problem</c> the words to show when the host said something else (its refusal, or nothing readable).</summary>
    private static (string? Problem, bool Known, int Iterations, byte[] Salt, byte[] Nonce) ReadChallenge((byte Kind, byte[] Body)? message)
    {
        if (message is { Kind: BridgeAuth.Result } refusal) return (Said(refusal.Body), false, 0, [], []);
        if (message is not { Kind: BridgeAuth.Challenge } c || c.Body.Length != 1 + 4 + AccountPasswords.SaltBytes + AccountPasswords.NonceBytes)
            return ("The host did not answer.", false, 0, [], []);
        var iterations = BitConverter.ToInt32(c.Body, 1);
        if (iterations is < 10_000 or > 10_000_000) return ("The host asked for an unusable password check.", false, 0, [], []);
        return (null, c.Body[0] == 1, iterations, c.Body[5..(5 + AccountPasswords.SaltBytes)], c.Body[(5 + AccountPasswords.SaltBytes)..]);
    }

    /// <summary>Signs in with the account and password; null when signed in, else what the host or the exchange said.</summary>
    private async Task<string?> SignInAsync(WebSocket socket, CancellationToken cancel)
    {
        if (account.Length == 0 || password.Length == 0)
            return "This world asks for a password. Enter your account name and a password (at least 6 characters) before joining.";
        await BridgeAuth.SendAsync(socket, BridgeAuth.Account, Encoding.UTF8.GetBytes(account), cancel);
        var challenge = await BridgeAuth.ReceiveAsync(socket, cancel);
        if (challenge is { Kind: BridgeAuth.Result } early) return Said(early.Body);
        if (challenge is not { Kind: BridgeAuth.Challenge } c || c.Body.Length != 1 + 4 + AccountPasswords.SaltBytes + AccountPasswords.NonceBytes)
            return "The host did not answer the sign-in.";
        var known = c.Body[0] == 1;
        Log.Info("[progress:challenge] Account challenge received.");
        var iterations = BitConverter.ToInt32(c.Body, 1);
        if (iterations is < 10_000 or > 10_000_000) return "The host asked for an unusable password check.";
        var salt = c.Body[5..(5 + AccountPasswords.SaltBytes)];
        var nonce = c.Body[(5 + AccountPasswords.SaltBytes)..];
        if (known)
            await BridgeAuth.SendAsync(socket, BridgeAuth.Proof, AccountPasswords.Proof(password, salt, iterations, account, nonce), cancel);
        else
        {
            // A launcher with a registration of its own (AC2ModL's REGISTER) does not create an account by a mistyped name at sign-in.
            if (!allowNewAccount) return $"There is no account '{account}' on this world yet. Check the name, or press REGISTER to create it with a PIN code.";
            if (password.Length is < AccountPasswords.MinLength or > AccountPasswords.MaxLength)
                return $"Choose a password of {AccountPasswords.MinLength} to {AccountPasswords.MaxLength} characters for account '{account}'.";
            await BridgeAuth.SendAsync(socket, BridgeAuth.Claim, AccountPasswords.StoredKeyOf(AccountPasswords.ClientKey(password, salt, iterations)), cancel);
        }
        Log.Info("[progress:proof] Account proof sent.");
        if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Result } result) return "The host did not answer the sign-in.";
        if (result.Body.Length == 0 || result.Body[0] != BridgeAuth.SignedIn) return Said(result.Body);
        Log.Info(Encoding.UTF8.GetString(result.Body, 1, result.Body.Length - 1));
        Log.Info("[progress:authenticated] World accepted the sign-in.");
        return null;
    }

    private static string Said(byte[] body) =>
        body.Length > 1 ? Encoding.UTF8.GetString(body, 1, Math.Min(body.Length - 1, 400)) : "The host refused the sign-in.";

    private static UdpClient Bind(int port)
    {
        var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        if (OperatingSystem.IsWindows())
        {
            // The game client closing its socket must not break the next receive.
            const int sioUdpConnReset = unchecked((int)0x9800000C);
            udp.Client.IOControl(sioUdpConnReset, new byte[4], null);
        }
        return udp;
    }
}
