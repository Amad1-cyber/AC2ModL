using System.Globalization;
using System.Net;

namespace AC2ModL;

/// <summary>Checks for the three values the game is started with. Nothing unchecked reaches the command line.</summary>
internal static class Validation
{
    public const int DefaultPort = 9000;

    /// <summary>
    /// Tidies a pasted address: drops "https://", any path, a trailing dot, and moves a ":port" suffix into
    /// <paramref name="port"/>. Cloudflare dashboards and browsers tend to hand out the full URL.
    /// </summary>
    public static string NormalizeHost(string input, out int? port)
    {
        port = null;
        var text = input.Trim();
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) text = text[(scheme + 3)..];
        var cut = text.IndexOfAny(['/', '?', '#']);
        if (cut >= 0) text = text[..cut];

        var colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(':') == colon &&
            int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            port = parsed;
            text = text[..colon];
        }
        return text.Trim().TrimEnd('.').ToLowerInvariant();
    }

    public static string? CheckHost(string host)
    {
        if (host.Length == 0) return "Enter the hostname of your Cloudflare-hosted server.";

        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || host.Split('.').Length != 4)
                return "Use an IPv4 address in four numbers, or a hostname with an A record.";
            var first = ip.GetAddressBytes()[0];
            return first is 0 or >= 224 ? "That is not a usable server address." : null;
        }

        if (host.All(c => char.IsAsciiDigit(c) || c == '.') || Uri.CheckHostName(host) != UriHostNameType.Dns ||
            host.Split('.').Any(label => label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-' ||
                                         label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            return "Enter a hostname such as play.example.net (letters, digits, dots and dashes).";
        return null;
    }

    public static string? CheckPort(string text, out int port)
    {
        port = 0;
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65534)
            return "The port is a number from 1 to 65534.";
        return null;
    }

    /// <summary>A PIN code is the digits of an account's login on the online world (which asks for at least 6 characters): 6 to 12 of them.</summary>
    public const int PinMin = 6, PinMax = 12;

    public static string? CheckPin(string pin) =>
        pin.Length is < PinMin or > PinMax || !pin.All(char.IsAsciiDigit) ? $"A PIN code is {PinMin} to {PinMax} digits (0 to 9)." : null;

    public static string? CheckAccount(string account)
    {
        if (account.Length is < 3 or > 32) return "The account name is 3 to 32 characters.";
        if (!account.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            return "The account name may use letters, digits, dots, dashes and underscores only.";
        return null;
    }
}
