using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MODAC2.Online;

namespace MODAC2.Server;

/// <summary>
/// Carries the game's UDP datagrams over WebSockets so a Cloudflare quick tunnel (HTTP only) can reach this server.
/// Each remote player gets one UDP socket, so the server sees one stable source port per player for both of its ports.
/// A message is one datagram: a channel byte (0 = login port, 1 = game port) followed by the datagram.
/// <para>
/// Before any datagram passes, the player signs in (<see cref="BridgeAuth"/>): with <paramref name="passwords"/> on, each
/// account has a password (<see cref="AccountPasswords"/>, next to <paramref name="dataPath"/>), and banned accounts are turned
/// away with the reason. Afterwards the bridge only lets the game log in as the account that signed in, and only lets it
/// address the connection the server gave it, so one visitor cannot speak for another's connection.
/// </para>
/// </summary>
internal sealed class TunnelHost(int httpPort, string token, IPAddress serverAddress, int serverPort, bool passwords = false, string dataPath = "",
    string bind = "127.0.0.1", (string Token, Func<string, IReadOnlyList<string>> Run)? admin = null, int lanPort = 0, bool wanOpen = false)
{
    // wanOpen (--wan on, the Legions Server Tool's WAN, IP address and rented-server hosting): the lanPort listener also takes players
    // from the internet, at a port the host forwards (or a server's public address). Their sign-in is the same: the join token, then
    // the account's PIN code, with the same limits on failures and new accounts per address.
    /// <summary>Where a cloud world takes the host's commands (POST, one line, <c>Authorization: Bearer</c> the admin token).</summary>
    public const string AdminPath = "/h";

    /// <summary>How many players may be signed in through the bridge at once (Networking grade 3: 32, was 8).</summary>
    private const int MaxSessions = 64; // (a Player with its Messenger open holds a second connection)
    private const int MaxFailures = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(5);
    private static readonly Regex AccountPattern = new(@"^[A-Za-z0-9_.\-]{1,32}$", RegexOptions.CultureInvariant);

    private readonly IPEndPoint _logon = new(serverAddress, serverPort);
    private readonly IPEndPoint _game = new(serverAddress, serverPort + 1);
    private readonly byte[] _token = Encoding.UTF8.GetBytes(token);
    private readonly string _data = Path.GetFullPath(dataPath.Length > 0 ? dataPath : Path.Combine(AppContext.BaseDirectory, "characters.json"));
    private readonly Dictionary<string, (int Failures, DateTime Until)> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly AddressGuard _addresses = new(); // failed sign-ins and new accounts per visitor address (AddressGuard.cs)
    private int _sessions;
    /// <summary>The accounts signed in right now, each with how many connections it has (players online: <see cref="OnlineCount"/>, and which of some names: <see cref="OnlineAmong"/>).</summary>
    private readonly Dictionary<string, int> _online = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many players are signed in right now (through the tunnel or on this network).</summary>
    internal int OnlineCount() { lock (_online) return _online.Values.Sum(); }

    /// <summary>How many accounts are signed in right now (one however many connections it holds): the world's player limit counts these.</summary>
    private int AccountsOnline() { lock (_online) return _online.Count; }

    /// <summary>Which of the named accounts are signed in right now (2 December 2026, your "add players online addition to the player" and the Player's friends list).</summary>
    internal List<string> OnlineAmong(IEnumerable<string> names)
    {
        lock (_online) return names.Where(n => n.Length > 0 && _online.TryGetValue(n, out var count) && count > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Joined(string account) { lock (_online) _online[account] = _online.GetValueOrDefault(account) + 1; _ = Messenger.PresenceChangedAsync(account); }
    private void Left(string account) { lock (_online) { var left = _online.GetValueOrDefault(account) - 1; if (left <= 0) _online.Remove(account); else _online[account] = left; } _ = Messenger.PresenceChangedAsync(account); }

    /// <summary>Whether the account is playing through this bridge now.</summary>
    private bool InGame(string account) { lock (_online) return _online.TryGetValue(account, out var count) && count > 0; }

    private MessengerHost? _messenger;
    /// <summary>The messenger (MessengerHost.cs): its records in social.json beside the account file; an account is one with a password in accounts.json.</summary>
    internal MessengerHost Messenger => _messenger ??= new MessengerHost(new MessengerStore(Path.Combine(Folder, "social.json")),
        name => AccountPattern.IsMatch(name) && new AccountPasswords(Path.Combine(Folder, "accounts.json")).Find(name) is { HasPassword: true }, InGame);

    private string Folder => Path.GetDirectoryName(_data)!;

    /// <summary>Runs until cancelled. Returns 0 on a clean stop, 1 if the address could not be opened.</summary>
    public async Task<int> RunAsync(CancellationToken cancel)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://{bind}:{httpPort}/");
        try { listener.Start(); }
        catch (HttpListenerException ex)
        {
            Log.Warn($"Could not listen on {bind}:{httpPort}: {ex.Message}");
            return 1;
        }
        Log.Info($"{TunnelLink.HostListeningText} on {bind}:{httpPort}; forwarding to UDP {serverPort} and {serverPort + 1} on {serverAddress}. " +
                 (passwords ? $"Passwords are on ({Path.Combine(Folder, "accounts.json")})." : "Passwords are off."));
        using var stop = cancel.Register(() => listener.Close());
        // Players on this network join directly (LanDiscovery.cs): a listener of their own, and the answer to their broadcast.
        if (lanPort > 0)
        {
            _ = RunLanAsync(cancel);
            _ = LanDiscovery.AnswerAsync(Encoding.UTF8.GetString(_token), lanPort, cancel);
        }

        while (!cancel.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { break; }
            _ = HandleAsync(context, cancel);
        }
        return 0;
    }

    private bool TokenMatches(string candidate) =>
        CryptographicOperations.FixedTimeEquals(_token, Encoding.UTF8.GetBytes(candidate));

    private async Task HandleAsync(HttpListenerContext context, CancellationToken cancel)
    {
        var counted = false;
        try
        {
            var request = context.Request;
            if (request.Url?.AbsolutePath == AdminPath)
            {
                await AnswerHostCommandAsync(context, cancel);
                return;
            }
            if (!request.IsWebSocketRequest || request.Url?.AbsolutePath != TunnelLink.Path)
            {
                // Someone opened the tunnel address in a browser: confirm something is there, and how many players are signed in (a header, so the site's check, which wants the
                // plain "ok", reads it as before). /online?names=a,b asks which of those accounts are signed in: only the names given can be learned about, at most 25.
                var body = "ok"u8.ToArray();
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/plain";
                context.Response.Headers["X-Players"] = OnlineCount().ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (request.Url?.AbsolutePath == "/online")
                {
                    var asked = (request.QueryString["names"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Where(n => n.Length is >= 3 and <= 32 && n.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')).Take(25).ToList();
                    body = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { players = OnlineCount(), online = OnlineAmong(asked) }));
                    context.Response.ContentType = "application/json; charset=utf-8";
                }
                context.Response.ContentLength64 = body.Length;
                await context.Response.OutputStream.WriteAsync(body, cancel);
                context.Response.Close();
                return;
            }

            var offered = (request.Headers["Sec-WebSocket-Protocol"] ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var chosen = offered.FirstOrDefault(p => p.StartsWith(TunnelLink.SubprotocolPrefix, StringComparison.Ordinal) &&
                                                     TokenMatches(p[TunnelLink.SubprotocolPrefix.Length..]));
            var address = request.Headers["CF-Connecting-IP"];
            var from = address ?? "an unknown address";
            if (_addresses.Blocked(address, DateTime.UtcNow) is { } wait)
            {
                context.Response.StatusCode = 429;
                context.Response.Close();
                Log.Warn($"Refused a tunnel connection from {from}: too many failed sign-ins from that address ({wait} minute(s) to wait).");
                return;
            }
            if (chosen is null)
            {
                _addresses.Failed(address, DateTime.UtcNow);
                context.Response.StatusCode = 403;
                context.Response.Close();
                Log.Warn($"Refused a tunnel connection from {from}: the join token was wrong or missing.");
                return;
            }
            if (Interlocked.Increment(ref _sessions) > MaxSessions)
            {
                Interlocked.Decrement(ref _sessions);
                context.Response.StatusCode = 503;
                context.Response.Close();
                Log.Warn($"Refused a tunnel connection from {from}: {MaxSessions} players are already connected.");
                return;
            }
            counted = true;

            var accepted = await context.AcceptWebSocketAsync(chosen, TimeSpan.FromSeconds(20));
            await RunSessionAsync(accepted.WebSocket, from, address, "", cancel);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"A tunnel session ended: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (counted) Interlocked.Decrement(ref _sessions);
            try { context.Response.Abort(); } catch (Exception) { /* already closed */ }
        }
    }

    /// <summary>A player's whole visit once the WebSocket is open (through Cloudflare or on this network): the sign-in, then the datagrams.</summary>
    private async Task RunSessionAsync(WebSocket socket, string from, string? address, string route, CancellationToken cancel)
    {
        var account = await SignInAsync(socket, from, cancel, address);
        if (account is null)
        {
            // The refusal (or the result of a password change) was just sent. Closing the connection at once could discard what the player has not read yet (an abrupt close
            // does that on Windows, and the player saw "The host did not answer the sign-in" instead of the reason), so the close is done properly: the player's own close is
            // waited for, for up to three seconds.
            if (socket.State == WebSocketState.Open)
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    limit.CancelAfter(TimeSpan.FromSeconds(3));
                    await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "refused", limit.Token);
                }
                catch (Exception) { /* the player has gone, or did not answer in time: the connection ends here either way */ }
            return;
        }
        Log.Info($"A remote player connected through the tunnel{route} from {from}{(account.Length > 0 ? $" as '{account}'" : "")} ({_sessions} online).");
        var began = DateTime.UtcNow;
        Joined(account);
        try { await PumpAsync(socket, account, from, cancel); }
        finally { Left(account); }
        Log.Info($"The remote player from {from} left the tunnel{route} after {(DateTime.UtcNow - began).TotalMinutes:0.#} minute(s).");
    }

    // ---- players on this network ----------------------------------------------------------------------------------------

    private async Task RunLanAsync(CancellationToken cancel)
    {
        TcpListener listener;
        try { listener = new TcpListener(IPAddress.Any, lanPort); listener.Start(); }
        catch (SocketException ex)
        {
            Log.Warn($"Could not listen for players on this network (TCP {lanPort}): {ex.Message}. They join through www.mod-ac2.net as before.");
            return;
        }
        Log.Info(wanOpen
            ? $"Direct play: players on this network and on the internet join at TCP {lanPort} (forward that TCP port to this PC for the internet; " +
              $"players on this network also find it by a broadcast on UDP {LanDiscovery.DiscoveryPort})."
            : $"LAN play: players on this network join directly at TCP {lanPort}, found by a broadcast on UDP {LanDiscovery.DiscoveryPort} " +
              "(if Windows Firewall asks, allow it for private networks).");
        using var stop = cancel.Register(listener.Stop);
        while (!cancel.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(cancel); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { break; }
            _ = HandleLanAsync(tcp, cancel);
        }
    }

    private async Task HandleLanAsync(TcpClient tcp, CancellationToken cancel)
    {
        var counted = false;
        using (tcp)
        {
            try
            {
                tcp.NoDelay = true;
                // This network only, unless the host opened the port to the internet (wanOpen).
                if ((tcp.Client.RemoteEndPoint as IPEndPoint)?.Address is not { } remote || (!wanOpen && !LanDiscovery.IsPrivate(remote))) return;
                var from = (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
                if (_addresses.Blocked(from, DateTime.UtcNow) is { } wait)
                {
                    Log.Warn($"Refused a LAN connection from {from}: too many failed sign-ins from that address ({wait} minute(s) to wait).");
                    return;
                }
                var stream = tcp.GetStream();
                var chosen = await LanHandshakeAsync(stream, cancel);
                if (chosen is null)
                {
                    _addresses.Failed(from, DateTime.UtcNow);
                    Log.Warn($"Refused a LAN connection from {from}: it was not a bridge with the join token.");
                    return;
                }
                if (Interlocked.Increment(ref _sessions) > MaxSessions)
                {
                    Interlocked.Decrement(ref _sessions);
                    Log.Warn($"Refused a LAN connection from {from}: {MaxSessions} players are already connected.");
                    return;
                }
                counted = true;
                using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
                {
                    IsServer = true, SubProtocol = chosen, KeepAliveInterval = TimeSpan.FromSeconds(20)
                });
                await RunSessionAsync(socket, from, from, " (LAN)", cancel);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"A LAN session ended: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                if (counted) Interlocked.Decrement(ref _sessions);
            }
        }
    }

    private const string Crlf = "\r\n";

    /// <summary>
    /// The WebSocket upgrade by hand (a listener on every address of this PC needs no URL reservation this way): the request must be a WebSocket
    /// upgrade of the bridge's path that offers the join token as its subprotocol. Returns the subprotocol to answer with, or null (answered 4xx).
    /// </summary>
    private async Task<string?> LanHandshakeAsync(NetworkStream stream, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var head = new byte[8192]; var used = 0;
        while (true)
        {
            if (used == head.Length) return await RefuseAsync(stream, "431 Request Header Fields Too Large", limit.Token);
            var read = await stream.ReadAsync(head.AsMemory(used), limit.Token);
            if (read == 0) return null;
            used += read;
            if (Encoding.ASCII.GetString(head, 0, used).Contains(Crlf + Crlf, StringComparison.Ordinal)) break;
        }
        var lines = Encoding.ASCII.GetString(head, 0, used).Split(Crlf);
        var request = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
            if (line.IndexOf(':') is var colon and > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        if (request.Length < 2 || request[0] != "GET" || request[1] != TunnelLink.Path ||
            !headers.GetValueOrDefault("Upgrade", "").Equals("websocket", StringComparison.OrdinalIgnoreCase) ||
            headers.GetValueOrDefault("Sec-WebSocket-Key", "") is not { Length: > 0 } key)
            return await RefuseAsync(stream, "400 Bad Request", limit.Token);
        var offered = headers.GetValueOrDefault("Sec-WebSocket-Protocol", "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var chosen = offered.FirstOrDefault(p => p.StartsWith(TunnelLink.SubprotocolPrefix, StringComparison.Ordinal) && TokenMatches(p[TunnelLink.SubprotocolPrefix.Length..]));
        if (chosen is null) return await RefuseAsync(stream, "403 Forbidden", limit.Token);
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var reply = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols" + Crlf + "Upgrade: websocket" + Crlf + "Connection: Upgrade" + Crlf +
                                            $"Sec-WebSocket-Accept: {accept}" + Crlf + $"Sec-WebSocket-Protocol: {chosen}" + Crlf + Crlf);
        await stream.WriteAsync(reply, limit.Token);
        return chosen;
    }

    private static async Task<string?> RefuseAsync(NetworkStream stream, string status, CancellationToken cancel)
    {
        try { await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}{Crlf}Content-Length: 0{Crlf}Connection: close{Crlf}{Crlf}"), cancel); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
        return null;
    }

    // ---- the host's commands (a cloud world has no console) -------------------------------------------------------------

    private async Task AnswerHostCommandAsync(HttpListenerContext context, CancellationToken cancel)
    {
        var request = context.Request;
        var from = request.Headers["CF-Connecting-IP"] ?? "an unknown address";
        var given = Encoding.UTF8.GetBytes(request.Headers["Authorization"] ?? "");
        int status;
        string body;
        if (admin is not { } host || request.HttpMethod != "POST" ||
            !CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes("Bearer " + host.Token)))
        {
            status = 403; body = "refused";
            Log.Warn($"Refused a host command from {from}: the admin token was wrong or missing.");
        }
        else
        {
            using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
            var command = (await reader.ReadToEndAsync(cancel)).Trim();
            if (command.Length is 0 or > 512 || command.Any(char.IsControl)) { status = 400; body = "Send one command line of at most 512 characters."; }
            else if (command.Equals("stop", StringComparison.OrdinalIgnoreCase)) { status = 400; body = "A cloud world is stopped from Cloudflare (wrangler), not by a command."; }
            else
            {
                Log.Info($"Host command from {from}: {command}");
                var lines = await Task.Run(() => host.Run(command), cancel);
                status = 200; body = string.Join("\n", lines);
            }
        }
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes, cancel);
        context.Response.Close();
    }

    // ---- sign-in --------------------------------------------------------------------------------------------------------

    /// <summary>The account that signed in, "" when passwords are off, or null when the visitor was refused.</summary>
    private async Task<string?> SignInAsync(WebSocket socket, string from, CancellationToken cancel, string? address = null)
    {
        await BridgeAuth.SendAsync(socket, BridgeAuth.Hello, [passwords ? (byte)(BridgeAuth.PasswordsRequired | BridgeAuth.PasswordChange | BridgeAuth.MessengerSupported) : (byte)0], cancel);
        if (!passwords) return "";

        async Task<string?> Refuse(string reason, string log)
        {
            Log.Warn($"Refused a tunnel connection from {from}: {log}");
            try { await BridgeAuth.SendResultAsync(socket, false, reason, cancel); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* the visitor has already gone */ }
            return null;
        }

        if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Account or BridgeAuth.ChangeAccount or BridgeAuth.MessengerAccount } named)
            return await Refuse("This world asks for a password.", "it did not sign in (joining needs MOD-AC2S 0.4.22 or later).");
        var changing = named.Kind == BridgeAuth.ChangeAccount; // a player changing its password (account grade 3): no game follows
        var messaging = named.Kind == BridgeAuth.MessengerAccount; // a Player's messenger (0.4.94): no game follows either
        var account = Encoding.UTF8.GetString(named.Body).Trim();
        if (!AccountPattern.IsMatch(account))
        {
            _addresses.Failed(address, DateTime.UtcNow);
            return await Refuse("That account name cannot be used here (1 to 32 letters, digits, dot, dash or underscore).", "an unusable account name.");
        }
        if (LockedOut(account) is { } minutes)
            return await Refuse($"Too many wrong passwords for account '{account}'. Try again in {minutes} minute(s).", $"account '{account}' is locked after wrong passwords.");
        var bans = new BanList(Path.Combine(Folder, "bans.json")).Read();
        if (bans?.GetValueOrDefault(account) is { } ban)
            return await Refuse($"Account '{account}' is banned from this world{(ban.Reason.Length > 0 ? ": " + ban.Reason : ".")}", $"account '{account}' is banned.");

        var store = new AccountPasswords(Path.Combine(Folder, "accounts.json"));
        AccountPasswords.Entry? entry;
        try { entry = store.Find(account); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { return await Refuse("The host's account file cannot be read. Ask the host to look at the server's log.", ex.Message); }
        var known = entry is { HasPassword: true };
        if (changing && !known)
            return await Refuse($"Account '{account}' has no password on this world yet, so there is none to change. Join with it once to choose one.",
                                $"account '{account}' asked to change a password it does not have.");
        if (messaging && !known)
            return await Refuse($"Account '{account}' has no password on this world yet. Join the world with it once (press Play) to choose one, then the messenger opens.",
                                $"account '{account}' asked for the messenger without a password.");
        // The world's own rules (rules.json, ServerRules.cs): who makes accounts, and how many players may be in at once. An account
        // already playing may still come in (a second connection, or a rejoin after a dropped one).
        if (!known && !changing && !messaging && !ServerRules.Current.RegistrationOpen)
            return await Refuse($"Account '{account}' is not on this world yet, and its host adds the accounts. Ask the host for an account and its PIN code.",
                                $"account '{account}' has no PIN code and this world's host adds the accounts (rules.json).");
        if (!changing && !messaging && ServerRules.Current.MaxPlayers > 0 && !InGame(account) && AccountsOnline() >= ServerRules.Current.MaxPlayers)
            return await Refuse($"The world is full: {ServerRules.Current.MaxPlayers} players are in it. Try again in a while.",
                                $"account '{account}' was turned away: the world is full ({ServerRules.Current.MaxPlayers} players, rules.json).");
        if (!known && !MayChoose(account, entry))
            return await Refuse($"Account '{account}' already has characters on this world but no password yet. Ask the host to use " +
                                "Password reset for it in Host controls, then join again; your password will be set then.",
                                $"account '{account}' has characters and no password (the host can allow it with: password reset {account}).");

        var nonce = RandomNumberGenerator.GetBytes(AccountPasswords.NonceBytes);
        var salt = known ? Convert.FromBase64String(entry!.Salt) : RandomNumberGenerator.GetBytes(AccountPasswords.SaltBytes);
        var iterations = known ? entry!.Iterations : AccountPasswords.Iterations;
        await BridgeAuth.SendAsync(socket, BridgeAuth.Challenge, [known ? (byte)1 : (byte)0, .. BitConverter.GetBytes(iterations), .. salt, .. nonce], cancel);
        var answer = await BridgeAuth.ReceiveAsync(socket, cancel);

        if (known)
        {
            if (answer is not { Kind: BridgeAuth.Proof } proof ||
                !AccountPasswords.Verify(Convert.FromBase64String(entry!.StoredKey), account, nonce, proof.Body))
            {
                Failed(account);
                _addresses.Failed(address, DateTime.UtcNow);
                return await Refuse($"Wrong password for account '{account}'.", $"a wrong password for account '{account}'.");
            }
            Succeeded(account);
            if (changing) return await ChangePasswordAsync(socket, account, entry!, from, cancel);
            if (messaging)
            {
                await BridgeAuth.SendResultAsync(socket, true, $"Signed in as '{account}'.", cancel);
                Log.Info($"'{account}' signed in to the messenger from {from}.");
                await Messenger.RunAsync(socket, account, cancel);
                return null;
            }
            await BridgeAuth.SendResultAsync(socket, true, $"Signed in as '{account}'.", cancel);
            Log.Info($"'{account}' {BridgeAuth.SignedInText} from {from}.");
            return account;
        }
        if (answer is not { Kind: BridgeAuth.Claim } claim || claim.Body.Length != AccountPasswords.KeyBytes)
            return await Refuse("The password could not be set.", $"no password was chosen for account '{account}'.");
        if (!_addresses.MayClaim(address, DateTime.UtcNow))
            return await Refuse("Too many new accounts from your connection in the last hour. Try again later.",
                                $"a new account '{account}' was refused: {AddressGuard.MaxClaims} new accounts from that address within the hour.");
        bool stored;
        try { stored = store.Claim(account, salt, iterations, claim.Body, e => MayChoose(account, e), DateTimeOffset.Now); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { return await Refuse("The host's account file cannot be changed. Ask the host to look at the server's log.", ex.Message); }
        if (!stored)
            return await Refuse($"A password was just set for account '{account}' by someone else. Join again with that password.",
                                $"account '{account}' was claimed meanwhile.");
        _addresses.Claimed(address, DateTime.UtcNow);
        await BridgeAuth.SendResultAsync(socket, true, $"Your password is set for account '{account}' on this world. Use it whenever you join.", cancel);
        Log.Info($"'{account}' {BridgeAuth.SignedInText} from {from} and chose its password.");
        return account;
    }

    /// <summary>
    /// The second half of a password change (account grade 3), after the player proved the old password: the player chooses the new one the way a new
    /// account does (a fresh salt from here, the key made from it back), and the host swaps it in under the account file's lock. The connection ends here
    /// either way, so this always returns null (no game follows); the result was sent to the player.
    /// </summary>
    private async Task<string?> ChangePasswordAsync(WebSocket socket, string account, AccountPasswords.Entry entry, string from, CancellationToken cancel)
    {
        async Task<string?> Fail(string reason, string log)
        {
            Log.Warn($"The password change for '{account}' from {from} did not happen: {log}");
            try { await BridgeAuth.SendResultAsync(socket, false, reason, cancel); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* the player has already gone */ }
            return null;
        }

        var salt = RandomNumberGenerator.GetBytes(AccountPasswords.SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(AccountPasswords.NonceBytes);
        await BridgeAuth.SendAsync(socket, BridgeAuth.Challenge, [0, .. BitConverter.GetBytes(AccountPasswords.Iterations), .. salt, .. nonce], cancel);
        if (await BridgeAuth.ReceiveAsync(socket, cancel) is not { Kind: BridgeAuth.Claim } claim || claim.Body.Length != AccountPasswords.KeyBytes)
            return await Fail("The new password could not be set.", "no new password key came.");
        bool stored;
        try
        {
            stored = new AccountPasswords(Path.Combine(Folder, "accounts.json"))
                .Replace(account, Convert.FromBase64String(entry.StoredKey), salt, AccountPasswords.Iterations, claim.Body, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { return await Fail("The host's account file cannot be changed. Ask the host to look at the server's log.", ex.Message); }
        if (!stored)
            return await Fail($"The password of account '{account}' was changed or reset by someone else just now. Try again with the current one.",
                              "the account's password was changed meanwhile.");
        await BridgeAuth.SendResultAsync(socket, true, $"Your password for account '{account}' is changed. Use the new one whenever you join.", cancel);
        Log.Info($"'{account}' changed its password from {from}.");
        return null;
    }

    /// <summary>
    /// A new player may choose an account's password when the host allowed it (Password reset), or when the account has no
    /// characters on this world yet. An account that already has characters and no password (the host's own, or a friend's
    /// from before passwords) cannot be taken over by whoever joins with its name first.
    /// </summary>
    private bool MayChoose(string account, AccountPasswords.Entry? entry) => entry is { Allowed: true } || (entry is null && !HasCharacters(account));

    private bool HasCharacters(string account)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(_data)) return false;
                using var document = JsonDocument.Parse(File.ReadAllText(_data));
                return document.RootElement.EnumerateArray().Any(c =>
                    c.TryGetProperty("Account", out var a) && string.Equals(a.GetString(), account, StringComparison.OrdinalIgnoreCase));
            }
            catch (IOException) when (attempt < 20) { Thread.Sleep(25); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return true; // when the saved characters cannot be read, assume the account has some
            }
        }
    }

    private int? LockedOut(string account)
    {
        lock (_failures)
            return _failures.TryGetValue(account, out var f) && f.Failures >= MaxFailures && f.Until > DateTime.UtcNow
                ? (int)Math.Ceiling((f.Until - DateTime.UtcNow).TotalMinutes) : null;
    }

    private void Failed(string account)
    {
        lock (_failures)
        {
            var f = _failures.GetValueOrDefault(account);
            if (f.Until <= DateTime.UtcNow) f = default; // wrong passwords are forgotten five minutes after the last one
            _failures[account] = (f.Failures + 1, DateTime.UtcNow + Lockout);
        }
    }

    private void Succeeded(string account) { lock (_failures) _failures.Remove(account); }

    // ---- the datagrams --------------------------------------------------------------------------------------------------

    /// <summary>
    /// A player's UDP socket and what the server knows it by. The game's session in the server is tied to this socket's port, so while it lives a player
    /// whose WebSocket broke can come back through a new one and find the game exactly where it was (Networking grade 3: a Wi-Fi hiccup or a restarted
    /// tunnel no longer ends the visit). <see cref="Socket"/> is the session using it now, or null while it waits for the player to return.
    /// </summary>
    private sealed class Owned(UdpClient udp)
    {
        public UdpClient Udp { get; } = udp;
        /// <summary>The connection id the server gave this player (0 until it answers a login).</summary>
        public int Connection;
        public WebSocket? Socket;
        public DateTime ParkedUntil;
    }

    private readonly Dictionary<string, Owned> _owned = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How long a dropped player's place is kept, in step with the server's own idle limit (60 s): a little longer than the player's tries (30 s).</summary>
    private static readonly TimeSpan ResumeWindow = TimeSpan.FromSeconds(40);

    /// <summary>The live sockets, so "drop-sessions" on the bridge's input can cut them as a network failure would (a test aid: the player's bridge then comes back by itself).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<WebSocket, byte> LiveSockets = new();
    internal static int DropAll()
    {
        var count = 0;
        foreach (var live in LiveSockets.Keys) { try { live.Abort(); count++; } catch (Exception) { /* already gone */ } }
        return count;
    }

    private async Task PumpAsync(WebSocket socket, string account, string from, CancellationToken cancel)
    {
        // The player's own socket: the one a dropped visit left waiting (taking it over from a session the host has not yet noticed is gone), or a new one.
        Owned owned; var resumed = false;
        lock (_owned)
        {
            if (account.Length > 0 && _owned.TryGetValue(account, out var earlier))
            {
                owned = earlier; resumed = true;
                var old = owned.Socket;
                owned.Socket = socket; owned.ParkedUntil = default;
                if (old is not null) { try { old.Abort(); } catch (Exception) { /* already gone */ } }
            }
            else
            {
                var fresh = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                if (OperatingSystem.IsWindows())
                {
                    // A stopped server's ICMP "port unreachable" must not break the next receive.
                    const int sioUdpConnReset = unchecked((int)0x9800000C);
                    fresh.Client.IOControl(sioUdpConnReset, new byte[4], null);
                }
                owned = new Owned(fresh) { Socket = socket };
                if (account.Length > 0) _owned[account] = owned;
            }
        }
        if (resumed) Log.Info($"'{account}' came back from {from}: the game goes on where it was.");
        var udp = owned.Udp;
        LiveSockets[socket] = 0;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        bool toldLogin = false, toldTraffic = false;

        bool Allowed(ReadOnlySpan<byte> datagram)
        {
            if (BridgeAuth.IsLogin(datagram))
            {
                if (account.Length == 0) return true;
                var named = BridgeAuth.LoginAccount(datagram);
                if (named is not null && named.Equals(account, StringComparison.OrdinalIgnoreCase)) return true;
                if (!toldLogin) Log.Warn($"Refused a game login as '{named}' through the tunnel from {from}: that player signed in as '{account}'.");
                toldLogin = true;
                return false;
            }
            var recipient = BridgeAuth.Recipient(datagram);
            if (recipient == 0 || recipient == Volatile.Read(ref owned.Connection)) return true;
            if (!toldTraffic) Log.Warn($"Dropped game traffic from {from} addressed to another player's connection ({recipient}).");
            toldTraffic = true;
            return false;
        }

        // Two pumps and the latency meter's answers send on the one socket, one at a time.
        var sendLock = new SemaphoreSlim(1, 1);
        var toServer = Task.Run(async () =>
        {
            var buffer = new byte[TunnelLink.MaxDatagram + 1];
            while (socket.State == WebSocketState.Open)
            {
                var result = await TunnelFrames.ReceiveAsync(socket, buffer, linked.Token);
                if (result.MessageType == WebSocketMessageType.Close) break;
                // The latency meter (BridgeAuth.Ping): answered at once with the same bytes.
                if (result.EndOfMessage && result.Count == 10 && buffer[0] == BridgeAuth.Channel && buffer[1] == BridgeAuth.Ping)
                {
                    var pong = new byte[10]; buffer.AsSpan(0, 10).CopyTo(pong); pong[1] = BridgeAuth.Pong;
                    await sendLock.WaitAsync(linked.Token);
                    try { await socket.SendAsync(pong, WebSocketMessageType.Binary, true, linked.Token); }
                    finally { sendLock.Release(); }
                    continue;
                }
                if (!result.EndOfMessage || result.Count < 2 || buffer[0] > 1) continue; // not one of ours: drop it
                if (!Allowed(buffer.AsSpan(1, result.Count - 1))) continue;
                await udp.SendAsync(buffer.AsMemory(1, result.Count - 1), buffer[0] == 0 ? _logon : _game, linked.Token);
            }
        }, linked.Token);

        var toPlayer = Task.Run(async () =>
        {
            while (socket.State == WebSocketState.Open)
            {
                var received = await udp.ReceiveAsync(linked.Token);
                var channel = received.RemoteEndPoint.Port == _logon.Port ? 0 : received.RemoteEndPoint.Port == _game.Port ? 1 : -1;
                if (channel < 0 || received.Buffer.Length > TunnelLink.MaxDatagram) continue;
                // Everything the server sends this player names the player's connection; a new login gets a new one.
                if (BridgeAuth.Recipient(received.Buffer) is var id and not 0) Volatile.Write(ref owned.Connection, id);
                var message = new byte[received.Buffer.Length + 1];
                message[0] = (byte)channel;
                received.Buffer.CopyTo(message, 1);
                await sendLock.WaitAsync(linked.Token);
                try { await socket.SendAsync(message, WebSocketMessageType.Binary, true, linked.Token); }
                finally { sendLock.Release(); }
            }
        }, linked.Token);

        try { await Task.WhenAny(toServer, toPlayer); }
        finally
        {
            LiveSockets.TryRemove(socket, out _);
            linked.Cancel();
            try { await Task.WhenAll(toServer, toPlayer); } catch (Exception) { /* both pumps end by cancellation or a closed socket */ }
            if (socket.State == WebSocketState.Open)
                try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (Exception) { }
            Release(account, owned, socket);
        }
    }

    /// <summary>
    /// The visit is over: the player's socket waits <see cref="ResumeWindow"/> for them to come back (a dropped connection) and is closed after that. A visit a
    /// newer session took over (the player came back before the host noticed the old one was gone) leaves the socket to the newer one.
    /// </summary>
    private void Release(string account, Owned owned, WebSocket socket)
    {
        if (account.Length == 0) { owned.Udp.Dispose(); return; }
        lock (_owned)
        {
            if (!ReferenceEquals(owned.Socket, socket)) return;
            owned.Socket = null; owned.ParkedUntil = DateTime.UtcNow + ResumeWindow;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(ResumeWindow + TimeSpan.FromSeconds(1));
            lock (_owned)
            {
                if (owned.Socket is not null || owned.ParkedUntil > DateTime.UtcNow) return; // back again meanwhile
                if (_owned.TryGetValue(account, out var now) && ReferenceEquals(now, owned)) _owned.Remove(account);
            }
            owned.Udp.Dispose();
        });
    }
}
