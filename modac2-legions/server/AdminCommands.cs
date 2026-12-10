namespace MODAC2.Server;

/// <summary>
/// Admins in game chat (0.4.29): an account in <c>admins.json</c> may use the host's commands from chat as
/// <c>@host COMMAND</c> (<c>@host</c> alone lists them), answered in its chat. Only on a connection from this PC: the host's own
/// game, or a player the online world's bridge let in after checking that account's password (the bridge also makes sure the
/// game then logs in only as that account). The 2002 game cannot send a password, so a player on the LAN who connects directly
/// could name any account; such a connection never has the host's commands.
/// </summary>
internal sealed partial class GameServer
{
    private AdminList? _admins;
    private AdminList Admins => _admins ??= new AdminList(Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, "admins.json"));

    private bool HandleAdminCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (!command.StartsWith("@host", StringComparison.OrdinalIgnoreCase) || command.Length > 5 && !char.IsWhiteSpace(command[5])) return false;
        if (client.Playing is not { } character) return false;
        var admin = Admins.Contains(client.Account);
        if (!AdminRule.MayActAsHost(admin, client.Endpoint.Address))
        {
            client.Send(Script2002.Chat(admin
                ? "Host commands work only through the online world (where your password is checked) or on the host's PC."
                : "Only an admin account can use the host's commands.", 8));
            Log.Info($"{character.Name} (account {client.Account}, from {client.Endpoint.Address}) asked for a host command: refused.");
            return true;
        }
        var line = command[5..].Trim();
        if (line.Length == 0 || line.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            client.Send(Script2002.Chat(HostHelp.Replace("; stop.", ".") + " Type them after @host.", 8));
            return true;
        }
        if (line.Equals("stop", StringComparison.OrdinalIgnoreCase))
        { client.Send(Script2002.Chat("Stopping the server is for the host's PC only.", 8)); return true; }
        Log.Info($"Admin {client.Account} ({character.Name}) ran a host command: {line}");
        var answer = Log.Capture(() => ExecuteHostCommand(line));
        foreach (var said in answer.Where(l => l.StartsWith("Host: ", StringComparison.Ordinal)))
            client.Send(Script2002.Chat(said[6..], 8));
        return true;
    }

    private void ListAdmins()
    {
        var names = Admins.Names();
        Log.Info(names.Count == 0 ? "Host: no admin accounts (admin NAME adds one)." : $"Host: admin accounts: {string.Join(", ", names)}.");
    }

    private void HostAdmin(string account, bool admin)
    {
        if (!AccountPattern.IsMatch(account)) { Log.Info("Host: an account name has 1 to 32 letters, digits, dots, dashes or underscores."); return; }
        var changed = Admins.Change(account, admin);
        Log.Info(admin
            ? changed ? $"Host: {account} is an admin: the host's commands in chat (@host), from this PC or through the online world." : $"Host: {account} was already an admin."
            : changed ? $"Host: {account} is no longer an admin." : $"Host: {account} was not an admin.");
    }
}
