namespace LegionsServerTool;

/// <summary>
/// The step-by-step guide the GUIDE tab shows: what to do, in order, for the way the host chose to open the world (this PC, the
/// home network, the internet by IP address on this PC or a rented server, or a Cloudflare tunnel), with the world's own addresses
/// and ports filled in. GUIDE.md beside the tool is the same guide for reading on its own.
/// </summary>
public static class Guide
{
    public sealed record Step(string Title, string Text);

    /// <summary>The address and port players type in AC2ModL's "Join a private world", or null while it is not known yet.</summary>
    public static string? PlayerAddress(ServerProfile p, string? quickTunnel) => p.Reach switch
    {
        Reach.ThisPc => $"127.0.0.1:{p.BridgePort}",
        Reach.Lan => p.LanAddress.Length > 0 ? $"{p.LanAddress}:{p.PlayersPort}" : null,
        Reach.Internet => p.PublicAddress.Length > 0 ? $"{p.PublicAddress}:{p.PlayersPort}" : null,
        _ => p.QuickTunnel ? quickTunnel is { Length: > 0 } url ? new Uri(url).Host : null : p.TunnelHostname.Length > 0 ? p.TunnelHostname : null,
    };

    /// <summary>The whole join link (address and code together), which AC2ModL's Join box also takes.</summary>
    public static string? JoinLink(ServerProfile p, string? quickTunnel) => PlayerAddress(p, quickTunnel) is not { } address ? null
        : p.Reach == Reach.Cloudflare ? $"wss://{address}/b#{p.Code}" : $"ws://{address}/b#{p.Code}";

    public static List<Step> For(ServerProfile p, string? quickTunnel)
    {
        var address = PlayerAddress(p, quickTunnel);
        var steps = new List<Step>
        {
            new("The world data", p.RentedServer
                ? "On your own PC, AC2ModL prepares the Legions world data from your game (AC2ModL, Settings, \"Legions world data\"). Copy that folder " +
                  "(%LOCALAPPDATA%\\AC2ModL\\servers\\legions-world\\dats) to this server, and choose it as this world's data (NEW WORLD, or the world's settings)."
                : "The world uses the Legions world data AC2ModL prepared from your game (AC2ModL, Settings, \"Legions world data\"). The tool finds it by itself."),
            new("Your rules", "In RULES choose the max level, the experience rates, how new characters start, how many players and characters, who makes " +
                              "accounts and who may use the test commands, then SAVE RULES. They take effect each time the world starts."),
            new("Accounts", "Players who may register make their own account and PIN code in AC2ModL (REGISTER on your world). If you add the accounts " +
                            "yourself (RULES, \"I add the accounts\"), add each player in ACCOUNTS and tell them their PIN code. Add an account for yourself " +
                            "as an admin if admins may use the test commands."),
        };

        switch (p.Reach)
        {
            case Reach.ThisPc:
                steps.Add(new("Only this PC", "Nothing on your network or the internet can reach this world: no router, firewall or port to set up."));
                break;
            case Reach.Lan:
                steps.Add(new("This PC's network address", $"Choose this PC's address on your network in HOSTING ({(p.LanAddress.Length > 0 ? p.LanAddress : "for example 192.168.1.20")}). " +
                                                           "If this PC is on the network twice (wired and Wi-Fi), choose the wired one."));
                steps.Add(new("Windows Firewall", $"Press ALLOW THROUGH FIREWALL (or allow it when Windows asks) so players on your network can reach TCP port {p.PlayersPort}."));
                break;
            case Reach.Internet when p.RentedServer:
                steps.Add(new("The server's firewall", $"In your provider's control panel, allow incoming TCP port {p.PlayersPort} (its firewall or \"security group\"). " +
                                                        "Then press ALLOW THROUGH FIREWALL here for Windows' own firewall."));
                steps.Add(new("The server's public address", "Type the server's public IPv4 address in HOSTING (your provider shows it; FIND asks the internet). " +
                                                              "A name of your own works too: point its DNS A record at that address."));
                steps.Add(new("Keep it running", "Leave the tool open on the server. With Remote Desktop, close the window (disconnect); do not sign out, or the world stops."));
                break;
            case Reach.Internet:
                steps.Add(new("Your public address", "Press FIND (or read the address in your router). If it begins with 100.64 to 100.127, your provider shares one " +
                                                     "address among many homes (carrier-grade NAT) and players cannot reach it: choose Cloudflare instead."));
                steps.Add(new("Your router", $"In your router's settings page (often http://192.168.1.1 or http://192.168.0.1; look for \"Port forwarding\", \"Virtual server\" " +
                                             $"or \"NAT\"), forward TCP port {p.PlayersPort}, the same number outside and inside, to {(p.LanAddress.Length > 0 ? p.LanAddress : "this PC's network address")}."));
                steps.Add(new("Windows Firewall", $"Press ALLOW THROUGH FIREWALL so TCP port {p.PlayersPort} is let in from the internet."));
                steps.Add(new("Test from outside", "Many routers do not let a PC at home reach its own public address. Test from outside your home (a friend, or a laptop on a " +
                                                   "phone's hotspot). Your public address can change: if players cannot join one day, FIND it again, or give them a dynamic DNS name."));
                break;
            case Reach.Cloudflare when p.QuickTunnel:
                steps.Add(new("cloudflared", "Press DOWNLOAD CLOUDFLARED once (Cloudflare's own program; AC2ModL's is used if it has one)."));
                steps.Add(new("A quick tunnel", "No account, router or firewall: START gives the world an address like word-word-word.trycloudflare.com. " +
                                                "It is new each time the world starts, so tell players the new one."));
                break;
            case Reach.Cloudflare:
                steps.Add(new("cloudflared", "Press DOWNLOAD CLOUDFLARED once (Cloudflare's own program)."));
                steps.Add(new("Your Cloudflare tunnel", "In Cloudflare (your domain on a Cloudflare account; the free plan works): Zero Trust, Networks, Tunnels, Create a tunnel " +
                                                        "(Cloudflared). Name it, and copy its token: the long text after --token in the install command Cloudflare shows."));
                steps.Add(new("Its public hostname", $"Still in the tunnel, add a public hostname, for example play.example.com, with Service HTTP and URL localhost:{p.BridgePort}. " +
                                                     "In HOSTING, paste the token and type the hostname. No router or firewall to set up."));
                break;
        }

        steps.Add(new("Start", "Press START. The ACTIVITY tab shows the world, its bridge and (for Cloudflare) the tunnel coming up."));
        steps.Add(new("Players join", $"In AC2ModL, players press \"Join a private world…\", type {(address is null ? "the address shown in HOSTING once it is known" : address)} " +
                                      $"and the server code {p.Code}, then REGISTER (or SIGN IN with the account you gave them) and PLAY. " +
                                      "COPY JOIN LINK in HOSTING gives both in one line they can paste."));
        return steps;
    }
}
