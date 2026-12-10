using System.Net;

namespace MODAC2.Server;

/// <summary>
/// Who may use the host's commands from game chat: an admin account (<c>admins.json</c>) on a connection from this PC: the
/// host's own game, or a player the online world's bridge let in after checking that account's password. The 2002 game cannot
/// send a password, so a player on the LAN who connects directly could name any account: such a connection never may.
/// </summary>
internal static class AdminRule
{
    public static bool MayActAsHost(bool admin, IPAddress from) => admin && IPAddress.IsLoopback(from);
}
