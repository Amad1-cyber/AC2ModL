using System.Globalization;
using MODAC2.Online;

namespace AC2ModL;

/// <summary>
/// A private Legions world: one a player hosts (the Legions Server Tool) on their own PC, their network or a rented server, reached
/// through its own PIN bridge rather than www.mod-ac2.net (10 December 2026, your "add to AC2ModL a join i.p address option that then
/// lets the user join a private world"). An address with a port (an IP address on the network or the internet) is a plain WebSocket
/// to that port; a name without a port is the host's own HTTPS address (a Cloudflare tunnel). The server code tells the host's bridge
/// which world is meant; each account's PIN code guards the account, as on www.mod-ac2.net.
/// </summary>
internal sealed record PrivateWorld(Uri Endpoint, string Code)
{
    /// <summary>The address as players type it: the host, and the port when there is one (no code).</summary>
    public string Address => Endpoint.IsDefaultPort ? Endpoint.Host : $"{Endpoint.Host}:{Endpoint.Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>This world's own part of the account book: its accounts and PIN codes are not www.mod-ac2.net's.</summary>
    public string Area => "legions@" + Address.ToLowerInvariant();

    /// <summary>The join link (kept in the settings and shown to copy): ws://HOST:PORT/b#CODE or wss://NAME/b#CODE.</summary>
    public string Link => $"{Endpoint}#{Code}";

    /// <summary>
    /// What a player typed or pasted: a join link (ws://, wss://, http:// or https://, with #CODE), or an address (an IP address or a
    /// name, with :PORT or without) and the code apart. Null, with the reason, when it is not one.
    /// </summary>
    public static PrivateWorld? Parse(string address, string code, out string problem)
    {
        address = address.Trim();
        code = code.Trim();
        problem = "";
        if (address.Length == 0) { problem = "Type the world's address: an IP address with its port (192.168.1.20:9450), or the host's server name."; return null; }
        if (address.Contains("://", StringComparison.Ordinal))
        {
            var link = address.Contains('#') || code.Length == 0 ? address : address + "#" + code;
            if (TunnelLink.TryParse(link, out var linked, out var token)) return new PrivateWorld(linked, token);
            problem = "That join link is not one AC2ModL can use. It looks like ws://192.168.1.20:9450/b#CODE or wss://play.example.com/b#CODE.";
            return null;
        }
        if (address.IndexOf('#') is var hash and >= 0)
        {
            if (code.Length == 0) code = address[(hash + 1)..].Trim();
            address = address[..hash].Trim();
        }
        if (!TunnelLink.IsValidToken(code))
        {
            problem = code.Length == 0 ? "Type the server code the host gave you." : "The server code is 16 to 64 letters, digits, - or _. Check it with the host.";
            return null;
        }
        var host = address;
        int? port = null;
        var colon = address.LastIndexOf(':');
        // An IPv6 address keeps its colons inside [ ]; a plain host:port has exactly one.
        if (colon > 0 && (address.StartsWith('[') ? address[colon - 1] == ']' : address.IndexOf(':') == colon))
        {
            if (!int.TryParse(address[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 65535)
            { problem = "The port is a number from 1 to 65535 (the host's Server Tool shows it)."; return null; }
            port = number;
            host = address[..colon];
        }
        var bare = host.Trim('[', ']');
        if (Uri.CheckHostName(bare) is UriHostNameType.Unknown || bare.Length == 0)
        { problem = $"\"{host}\" is not an IP address or a server name."; return null; }
        var authority = Uri.CheckHostName(bare) == UriHostNameType.IPv6 ? $"[{bare}]" : bare;
        var endpoint = port is { } p ? new Uri($"ws://{authority}:{p.ToString(CultureInfo.InvariantCulture)}{TunnelLink.Path}") : new Uri($"wss://{authority}{TunnelLink.Path}");
        return new PrivateWorld(endpoint, code);
    }

    /// <summary>A kept join link read back (null when it no longer reads).</summary>
    public static PrivateWorld? FromLink(string? link) => string.IsNullOrWhiteSpace(link) ? null : Parse(link, "", out _);
}
