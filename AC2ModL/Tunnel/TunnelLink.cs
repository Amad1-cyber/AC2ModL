using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// Compiled into both the server and the launcher so they agree on the link format.
namespace MODAC2.Online;

/// <summary>
/// The join link for an online world: <c>wss://host/b#token</c>. The token rides in the WebSocket subprotocol header,
/// never in the request URL. Nothing here carries the project's name: these strings travel through a third party.
/// </summary>
internal static class TunnelLink
{
    public const string Path = "/b";
    public const string SubprotocolPrefix = "bridge.";
    public const int MaxDatagram = 2048;

    /// <summary>
    /// Players on the host's own network join directly (Networking grade 3, LanDiscovery.cs): the bridge listens on TCP <see cref="LanPort"/>
    /// and answers the broadcast a joining player sends to UDP <see cref="LanDiscoveryPort"/>.
    /// </summary>
    public const int LanPort = 29481, LanDiscoveryPort = 29470;

    /// <summary>Log lines the launcher and the tests wait for.</summary>
    public const string HostListeningText = "Tunnel host listening";
    public const string JoinedText = "Connected to the online world.";

    /// <summary>
    /// Kingsland's own address, www.mod-ac2.net, through Cloudflare: the site's Worker passes /b on to the host's named tunnel.
    /// MOD-AC2S hosts the world only there, and the MOD-AC2S Player joins only there (or a world on the same PC, for tests).
    /// The code is public, as the Player is: the world is open to anyone who downloads it, and each account's password guards
    /// that account.
    /// </summary>
    public const string SiteHost = "www.mod-ac2.net";
    public const string SiteCode = "kingsland-open-world-2026";
    public static string SiteLink => $"wss://{SiteHost}{Path}#{SiteCode}";

    /// <summary>Whether a world's address is Kingsland's site (encrypted, its usual port) or on this PC.</summary>
    public static bool IsSiteOrLocal(Uri endpoint) =>
        endpoint.IsLoopback ||
        endpoint.Scheme == "wss" && endpoint.IsDefaultPort && endpoint.Host.Equals(SiteHost, StringComparison.OrdinalIgnoreCase);

#if OPEN_EDITION
    /// <summary>GH+ AC2, the open edition: the world the Player and the launcher may join is any host's, over an encrypted
    /// connection (wss), or one on this PC.</summary>
    public const bool OpenEdition = true;
    public static bool IsAllowedWorld(Uri endpoint) => endpoint.IsLoopback || endpoint.Scheme == "wss";
#else
    /// <summary>Mod-AC2: the world the Player joins is Kingsland at www.mod-ac2.net, or one on this PC (the host's tests).</summary>
    public const bool OpenEdition = false;
    public static bool IsAllowedWorld(Uri endpoint) => IsSiteOrLocal(endpoint);
#endif

    private static readonly Regex QuickTunnelUrl =
        new(@"https://[a-z0-9][a-z0-9-]*\.trycloudflare\.com", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A random 32-character token that is safe inside a WebSocket subprotocol name.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static bool IsValidToken(string? token) =>
        token is { Length: >= 16 and <= 64 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// The first quick-tunnel address in a line of cloudflared output, if there is one. Error lines also name
    /// <c>https://api.trycloudflare.com</c>, the service that hands addresses out; that is never a tunnel.
    /// </summary>
    public static string? FindQuickTunnelUrl(string line)
    {
        foreach (Match match in QuickTunnelUrl.Matches(line))
        {
            var url = match.Value.ToLowerInvariant();
            if (url != "https://api.trycloudflare.com") return url;
        }
        return null;
    }

    /// <summary>Builds <c>wss://host/b#token</c> from the address a tunnel reported (https://host or http://host:port).</summary>
    public static string Build(string tunnelAddress, string token)
    {
        if (!Uri.TryCreate(tunnelAddress, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "wss" or "ws"))
            throw new ArgumentException("Not a tunnel address.", nameof(tunnelAddress));
        if (!IsValidToken(token)) throw new ArgumentException("Not a valid token.", nameof(token));
        var scheme = uri.Scheme is "https" or "wss" ? "wss" : "ws";
        var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        return $"{scheme}://{authority}{Path}#{token}";
    }

    /// <summary>Splits a pasted join link into the WebSocket address to connect to and the token.</summary>
    public static bool TryParse(string? text, out Uri endpoint, out string token)
    {
        endpoint = null!; token = "";
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("wss" or "ws" or "https" or "http")) return false;
        var fragment = uri.Fragment.TrimStart('#');
        if (!IsValidToken(fragment) || uri.AbsolutePath is not ("/" or Path)) return false;
        var scheme = uri.Scheme is "wss" or "https" ? "wss" : "ws";
        var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        endpoint = new Uri($"{scheme}://{authority}{Path}");
        token = fragment;
        return true;
    }
}
