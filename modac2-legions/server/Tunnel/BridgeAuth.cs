using System.Net.WebSockets;
using System.Text;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// The sign-in both ends of the online bridge exchange before any game traffic passes. Its messages use channel 2 (the game's
/// datagrams use 0 and 1, and bridges before 0.4.22 drop anything else, so an older joining bridge simply ignores the host's
/// greeting). A message is <c>[2][kind][body]</c>:
/// <list type="number">
/// <item>host: <see cref="Hello"/> [flags] (1 = this world asks for a password)</item>
/// <item>player: <see cref="Account"/> [account name, UTF-8]</item>
/// <item>host: <see cref="Challenge"/> [known 0/1][iterations, 4 bytes][salt 16][nonce 16], or <see cref="Result"/> when refused at once</item>
/// <item>player: <see cref="Proof"/> [32] for a known account, or <see cref="Claim"/> [stored key 32] to choose the password</item>
/// <item>host: <see cref="Result"/> [0 = signed in, 1 = refused][message, UTF-8]</item>
/// </list>
/// A player who wants a new password instead of a game (account grade 3) starts with <see cref="ChangeAccount"/> [account name] in place of
/// <see cref="Account"/> and proves the old password the same way; the host then sends a second <see cref="Challenge"/> (unknown form: a fresh
/// salt, as for a new account), the player answers with a <see cref="Claim"/> of the key made from the new password, and the host ends with a
/// <see cref="Result"/>. No game follows. See <see cref="AccountPasswords"/> for the proof.
/// </summary>
internal static class BridgeAuth
{
    public const byte Channel = 2;
    public const byte Hello = 1, Account = 2, Challenge = 3, Proof = 4, Claim = 5, Result = 6;
    /// <summary>
    /// The latency meter (Networking grade 3): once signed in, the player sends [2][Ping][8 bytes: its clock] every couple of seconds and the host
    /// answers [2][Pong][the same 8 bytes] at once, so the player knows how long a message takes there and back. A bridge before grade 3 drops both.
    /// </summary>
    public const byte Ping = 7, Pong = 8;
    /// <summary>The player's first message when it changes its password (account grade 3): the same body as <see cref="Account"/>. A host before grade 3 refuses it.</summary>
    public const byte ChangeAccount = 9;
    /// <summary>The greeting's flags: bit 1, this world asks for a password; bit 2 (account grade 3), a player may change its own. Players test the bits, so older ones see only the first.</summary>
    public const byte PasswordsRequired = 1, PasswordChange = 2;
    /// <summary>
    /// The messenger (0.4.94, MessengerHost.cs): the greeting's bit 4 says this host has one. A Player that wants it opens a session with <see cref="MessengerAccount"/> [account name] in
    /// place of <see cref="Account"/>, proves the password as for a game, and after the host's <see cref="Result"/> exchanges <see cref="MessengerRequest"/>, <see cref="MessengerReply"/> and
    /// <see cref="MessengerPush"/> messages, whose body is JSON. No game follows.
    /// </summary>
    public const byte MessengerSupported = 4;
    public const byte MessengerAccount = 10, MessengerRequest = 12, MessengerReply = 13, MessengerPush = 14;
    public const byte SignedIn = 0, Refused = 1;

    /// <summary>How long either end waits for the other's next step.</summary>
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Log line the tests wait for when a password was checked.</summary>
    public const string SignedInText = "signed in through the tunnel";

    public static Task SendAsync(WebSocket socket, byte kind, byte[] body, CancellationToken cancel)
    {
        var message = new byte[2 + body.Length];
        message[0] = Channel; message[1] = kind;
        body.CopyTo(message, 2);
        return socket.SendAsync(message, WebSocketMessageType.Binary, true, cancel);
    }

    public static Task SendResultAsync(WebSocket socket, bool ok, string text, CancellationToken cancel) =>
        SendAsync(socket, Result, [ok ? SignedIn : Refused, .. Encoding.UTF8.GetBytes(text)], cancel);

    /// <summary>
    /// The next control message, or null when the other end closed, sent something else, or took longer than
    /// <see cref="StepTimeout"/> (which ends the connection: a WebSocket cannot be read again after a cancelled read).
    /// </summary>
    public static async Task<(byte Kind, byte[] Body)?> ReceiveAsync(WebSocket socket, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(StepTimeout);
        var buffer = new byte[512];
        try
        {
            var result = await TunnelFrames.ReceiveAsync(socket, buffer, limit.Token);
            if (result.MessageType == WebSocketMessageType.Close || !result.EndOfMessage || result.Count < 2 || buffer[0] != Channel) return null;
            return (buffer[1], buffer[2..result.Count]);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        catch (WebSocketException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>The account a game login packet names, or null when the datagram is not a login packet that can be read.</summary>
    public static string? LoginAccount(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length < 20 || (BitConverter.ToUInt32(datagram[4..]) & (uint)NetPacket.Flag.LOGON) == 0) return null;
        try
        {
            PacketFraming.Validate(datagram);
            using var reader = new PacketReader(new MemoryStream(datagram.ToArray()));
            var packet = new NetPacket(reader);
            // The same reading of the name as the server's own login handling.
            return packet.logonHeader is { } logon
                ? new string(logon.netAuth.accountName.Where(ch => !char.IsControl(ch)).Take(64).ToArray())
                : null;
        }
        catch (Exception) { return null; } // untrusted bytes: anything unreadable is simply not a login
    }

    public static bool IsLogin(ReadOnlySpan<byte> datagram) =>
        datagram.Length >= 20 && (BitConverter.ToUInt32(datagram[4..]) & (uint)NetPacket.Flag.LOGON) != 0;

    /// <summary>The connection a game packet is addressed to (the header's recipient id), 0 for a login.</summary>
    public static ushort Recipient(ReadOnlySpan<byte> datagram) => datagram.Length >= 14 ? BitConverter.ToUInt16(datagram[12..]) : (ushort)0;
}
