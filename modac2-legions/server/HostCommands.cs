using System.Globalization;
using System.Text.RegularExpressions;
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    public const string HostHelp =
        "Host commands: status; players; network (each connection: its address, packets awaiting acknowledgement, gaps); broadcast MESSAGE; sendhome CHARACTER; kick CHARACTER; " +
        "teleport CHARACTER to PLACE (another character, a town, a dungeon, or home) or teleport CHARACTER CELL X Y Z; " +
        "ban NAME [because REASON]; unban NAME; bans; reset CHARACTER confirm; password reset NAME; " +
        "admin ACCOUNT, unadmin ACCOUNT, admins (accounts with these commands in game chat as @host); audit (writes world-audit-DATE.md); stop.";

    /// <summary>An account name the launcher would accept; a ban may name one that has no characters.</summary>
    private static readonly Regex AccountPattern = new(@"^[A-Za-z0-9_.\-]{1,32}$", RegexOptions.CultureInvariant);

    private BanList? _bans;
    private BanList Bans => _bans ??= new BanList(Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, "bans.json"));
    private AccountPasswords? _passwords;
    private AccountPasswords Passwords => _passwords ??= new AccountPasswords(Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, "accounts.json"));
    private readonly Dictionary<string, float> _banNotices = new(StringComparer.OrdinalIgnoreCase);
    private float _banFileWarning;

    /// <summary>
    /// Commands from the host's local console or the launcher's private stdin pipe. Never called by a network request
    /// or player chat: an account name sent by a game cannot establish host privileges.
    /// </summary>
    public void ExecuteHostCommand(string command)
    {
        lock (_gate)
        {
            if (command.Length > 512 || command.Any(char.IsControl))
            { Log.Info("Host: use one line of at most 512 characters."); return; }
            var parts = command.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return;
            var argument = parts.Length == 2 ? parts[1] : "";
            switch (parts[0].ToLowerInvariant())
            {
                case "help" when argument.Length == 0: Log.Info(HostHelp); return;
                case "status" when argument.Length == 0:
                    var free = HostHealth.FreeSpace(_characters.FilePath);
                    Log.Info($"Host: up {HostHealth.Uptime(DateTime.UtcNow)}; storage {(free is { } f ? HostHealth.Megabytes(f) + " free" : "unknown")}" +
                        $"{(HostHealth.SpaceWarning(_characters.FilePath, free) is null ? "" : " (short: see the storage warning)")}; " +
                        $"development grade 3; {_clients.Count} connection(s), {_clients.Values.Count(c => c.SceneReady)} in the world; " +
                        $"{_clients.Values.Sum(c => c.OutstandingPackets)} packet(s) awaiting acknowledgement, {_clients.Values.Sum(c => c.MissingPackets)} receive gap(s). " +
                        "Player/skills, enemies/combat and quests: grade 2. Networking: grade 4 (see: network). Accounts: grade 3 (a player changes their own password in the Player). Graphics: optional grade 1 texture pass.");
                    return;
                case "players" when argument.Length == 0: ListPlayers(); return;
                case "network" when argument.Length == 0: ListNetwork(); return;
                case "audit" when argument.Length == 0:
                    try { Log.Info(WriteWorldAudit()); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Info("Host: the world audit could not be written: " + ex.Message); }
                    return;
                case "bans" when argument.Length == 0: ListBans(); return;
                case "broadcast" when argument.Length > 0:
                    var everyone = _clients.Values.Where(c => c.Playing is not null).ToList();
                    foreach (var player in everyone) player.Send(Script2002.Chat("[Host] " + argument, 8));
                    Log.Info($"Host: broadcast to {everyone.Count} character(s): {argument}");
                    return;
                case "sendhome" when argument.Length > 0: SendHome(argument); return;
                case "kick" when argument.Length > 0:
                    if (OnlineNamed(argument) is not { } kicked) return;
                    var name = kicked.Playing!.Name;
                    Disconnect(kicked, "The host disconnected you from this world.");
                    Log.Info($"Host: kicked {name}.");
                    return;
                case "teleport" when argument.Length > 0: HostTeleport(argument); return;
                case "ban" when argument.Length > 0: HostBan(argument); return;
                case "unban" when argument.Length > 0: HostUnban(argument); return;
                case "reset" when argument.Length > 0: HostReset(argument); return;
                case "password" when argument.StartsWith("reset ", StringComparison.OrdinalIgnoreCase):
                    HostPasswordReset(argument[6..].Trim()); return;
                case "admins" when argument.Length == 0: ListAdmins(); return;
                case "admin" when argument.Length > 0: HostAdmin(argument, admin: true); return;
                case "unadmin" when argument.Length > 0: HostAdmin(argument, admin: false); return;
                // A development world's character says a line (the real-game check drives the real game with it; SayGameplay.cs).
                case "as" when argument.Length > 0: HostAs(argument); return;
                default:
                    Log.Info("Host: unknown or incomplete command. Type help for the command list.");
                    return;
            }
        }
    }

    /// <summary>
    /// <c>network</c> (Networking grade 3): each connection as the server sees it: who, from where, how long ago it was heard, what is still
    /// unacknowledged either way, the packets the game sent twice, and the beat's own record. The latency each player's bridge measures is
    /// in their game window's caption; the bridge's log tells how each came in (through www.mod-ac2.net, or directly on this network).
    /// </summary>
    private void ListNetwork()
    {
        if (_clients.Count == 0) { Log.Info("Host: nobody is connected."); return; }
        foreach (var c in _clients.Values.OrderBy(c => c.Account))
            Log.Info($"Host: network: '{c.Account}'{(c.Playing is { } who ? $" ({who.Name})" : "")} from {c.Endpoint}, heard {Elapsed - c.LastHeard:0.0} s ago, " +
                     $"{c.OutstandingPackets} packet(s) unacknowledged by the game, {c.MissingPackets} missing from it, {c.DuplicatePackets} sent twice, {c.StaleMoves} stale move(s)" +
                     $"{(c.SceneReady ? ", in the world" : "")}.");
        Log.Info($"Host: network: the world beat is {TickMilliseconds} ms; position reports go on to who sees them as they arrive, and acknowledgements go every 0.5 s. " +
                 $"Grade 4: a jump a game reports is told to the players who see it (the arc follows as the game sends it), a player just seen is told again six times where they stand, " +
                 $"and a scene is made {SceneCreatesPerStep} objects at a time, {SceneStepSeconds * 1000:0} ms apart, not all at once.");
    }

    private void ListPlayers()
    {
        var players = _clients.Values.Where(c => c.Playing is not null).OrderBy(c => c.Playing!.Name).ToList();
        Log.Info($"Host: {players.Count} character(s) online.");
        foreach (var player in players)
        {
            var character = player.Playing!;
            var at = Position(character);
            Log.Info($"Host: {character.Name}, level {character.Level}{(character.GameMaster ? " (GM)" : "")}, {character.Species}, " +
                     $"{(character.Health == 0 ? "dead" : "alive")}, cell 0x{at.Cell:X8} ({at.X:F1}, {at.Y:F1}, {at.Z:F1}), account {player.Account}.");
        }
    }

    /// <summary>The one online character with this name, or null (and the host is told).</summary>
    private Connection? OnlineNamed(string name)
    {
        var matches = _clients.Values.Where(c => c.Playing?.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (matches.Count == 1) return matches[0];
        Log.Info($"Host: no unique online character named '{name.Trim()}'. Use players to see names.");
        return null;
    }

    /// <summary>Saves, says why, and disconnects (the avatar and its held items leave every observer's view).</summary>
    private void Disconnect(Connection target, string message)
    {
        // Save before disconnecting. If the write fails, the exception leaves the connection in place so the host can retry.
        _characters.Save();
        if (target.Playing is not null) target.Send(Script2002.Chat(message, 8));
        target.Flush(_gameSocket, WireTime, Elapsed);
        target.SendPacket(_gameSocket, WireTime, Elapsed, new NetPacket { flags = NetPacket.Flag.LOGOFF });
        Remove(target); // removes the avatar and held items from every observer, and saves again
    }

    private void SendHome(string name)
    {
        if (OnlineNamed(name) is not { } target) return;
        var saved = target.Playing!;
        if (saved.Health == 0)
        { Log.Info($"Host: {saved.Name} is dead. Use Resurrect before sending them home."); return; }
        Relocate(target, Appearance.Find(saved.Species, saved.Sex)!.Start);
        // Also covers a character whose original scene never completed loading.
        target.ProtectedUntil = Elapsed + CreatureAggression.ArrivalGrace;
        target.Send(Script2002.Chat("The host returned you to your starting place.", 8));
        Log.Info($"Host: sent {saved.Name} home.");
    }

    // ---- teleport -------------------------------------------------------------------------------------------------------

    private void HostTeleport(string argument)
    {
        string name, where;
        Placement? to = null;
        var split = argument.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
        var words = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (split > 0)
        {
            name = argument[..split].Trim();
            where = argument[(split + 4)..].Trim();
        }
        else if (words.Length >= 5 && TryCell(words[^4], out var cell) && TryNumber(words[^3], out var x) &&
                 TryNumber(words[^2], out var y) && TryNumber(words[^1], out var z))
        {
            name = string.Join(' ', words[..^4]);
            where = $"cell 0x{cell:X8} ({x:0.0}, {y:0.0}, {z:0.0})";
            var outdoor = OutdoorGrid.IsOutdoor(cell);
            if (outdoor ? x is < 0 or > 160 || y is < 0 or > 160 : _world?.Population.Surfaces.IsRoom(cell) != true)
            {
                Log.Info($"Host: {where} is not a place in this world (outdoor cells are 0x..0001 to 0x..0040 with x and y from 0 to 160; " +
                         "an indoor cell must be one of the world's rooms).");
                return;
            }
            to = new Placement(outdoor ? OutdoorGrid.CellAt(cell >> 16, x, y) : cell, x, y, z, 0);
        }
        else
        {
            Log.Info("Host: teleport CHARACTER to PLACE (another character, a town, a dungeon, or home), " +
                     "or teleport CHARACTER CELL X Y Z (for example: teleport Hero 0x75B90031 131.1 13.5 126.6).");
            return;
        }
        if (OnlineNamed(name) is not { } target) return;
        var moving = target.Playing!;
        if (moving.Health == 0)
        { Log.Info($"Host: {moving.Name} is dead. Use Resurrect before moving them."); return; }
        if (to is null)
        {
            (to, var named) = PlaceNamed(where, moving);
            if (to is null)
            {
                Log.Info($"Host: no place called '{where}'. Use another online character's name, a town " +
                         $"({string.Join(", ", Events.Towns.Select(t => t.Name))}), a dungeon (@dungeons lists them), home, or CELL X Y Z.");
                return;
            }
            where = named;
        }
        Relocate(target, to);
        target.ProtectedUntil = Elapsed + CreatureAggression.ArrivalGrace;
        target.Send(Script2002.Chat($"The host moved you to {where}.", 8));
        Log.Info($"Host: teleported {moving.Name} to {where}, cell 0x{to.Cell:X8} ({to.X:F1}, {to.Y:F1}, {to.Z:F1}).");
    }

    private (Placement? At, string Name) PlaceNamed(string place, SavedCharacter moving)
    {
        if (place.Equals("home", StringComparison.OrdinalIgnoreCase) || place.Equals("start", StringComparison.OrdinalIgnoreCase))
            return (Appearance.Find(moving.Species, moving.Sex)!.Start, "their starting place");
        var other = _clients.Values.FirstOrDefault(c => c.Playing is { } p && p != moving && p.Name.Equals(place, StringComparison.OrdinalIgnoreCase));
        if (other is not null) return (Position(other.Playing!), other.Playing!.Name);
        static string Bare(string s) => s.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? s[4..] : s;
        var town = Events.Towns.FirstOrDefault(t => Bare(t.Name).Equals(Bare(place), StringComparison.OrdinalIgnoreCase));
        if (town is not null) return (new Placement(town.Cell, town.X, town.Y, town.Z, 0), town.Name);
        if (_world is null) return (null, place);
        var dungeons = _world.Population.DungeonList;
        var dungeon = dungeons.FirstOrDefault(d => Bare(d.Name).Equals(Bare(place), StringComparison.OrdinalIgnoreCase));
        if (dungeon is null)
        {
            var partial = dungeons.Where(d => d.Name.Contains(place, StringComparison.OrdinalIgnoreCase)).ToList();
            if (partial.Count == 1) dungeon = partial[0];
        }
        return dungeon is null ? (null, place) : (dungeon.Inside, dungeon.Name);
    }

    private static bool TryCell(string text, out uint cell)
    {
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cell) && (cell & 0xFFFF) != 0;
    }

    private static bool TryNumber(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    // ---- bans -----------------------------------------------------------------------------------------------------------

    /// <summary>A character's account, or the name itself when it is an account name (one that may have no characters yet).</summary>
    private string? AccountNamed(string name)
    {
        name = name.Trim();
        if (_characters.Named(name) is { } character) return character.Account;
        var connected = _clients.Values.FirstOrDefault(c => c.Account.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (connected is not null) return connected.Account;
        return AccountPattern.IsMatch(name) ? name : null;
    }

    private void HostBan(string argument)
    {
        var split = argument.IndexOf(" because ", StringComparison.OrdinalIgnoreCase);
        var name = (split > 0 ? argument[..split] : argument).Trim();
        var reason = split > 0 ? argument[(split + 9)..].Trim() : "";
        if (AccountNamed(name) is not { } account)
        { Log.Info($"Host: no character or account named '{name}'."); return; }
        if (!Bans.Change(account, new BanList.Ban { Since = DateTimeOffset.Now, Reason = reason }))
        { Log.Warn($"Host: {Path.GetFileName(Bans.FilePath)} cannot be read, so the ban was not saved. Fix or remove the file first."); return; }
        var closed = 0;
        foreach (var connection in _clients.Values.Where(c => c.Account.Equals(account, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Disconnect(connection, "The host banned this account from this world." + (reason.Length > 0 ? " Reason: " + reason : ""));
            closed++;
        }
        Log.Info($"Host: banned account '{account}'{(reason.Length > 0 ? $" ({reason})" : "")}; {closed} connection(s) closed. " +
                 $"Its characters are kept; unban {account} lets it back in.");
    }

    private void HostUnban(string name)
    {
        if (AccountNamed(name) is not { } account)
        { Log.Info($"Host: no character or account named '{name.Trim()}'."); return; }
        var bans = Bans.Read();
        if (bans is null)
        { Log.Warn($"Host: {Path.GetFileName(Bans.FilePath)} cannot be read. Fix or remove the file first."); return; }
        if (!bans.ContainsKey(account)) { Log.Info($"Host: account '{account}' is not banned."); return; }
        Bans.Change(account, null);
        _banNotices.Remove(account);
        Log.Info($"Host: unbanned account '{account}'.");
    }

    private void ListBans()
    {
        var bans = Bans.Read();
        if (bans is null) { Log.Warn($"Host: {Path.GetFileName(Bans.FilePath)} cannot be read."); return; }
        Log.Info($"Host: {bans.Count} banned account(s).");
        foreach (var (account, ban) in bans.OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase))
            Log.Info($"Host: '{account}' since {ban.Since:yyyy-MM-dd HH:mm}{(ban.Reason.Length > 0 ? $": {ban.Reason}" : "")}.");
    }

    /// <summary>True when a new login for this account must be refused (said in the log at most every 30 seconds).</summary>
    private bool IsBanned(string account, System.Net.IPEndPoint from)
    {
        var bans = Bans.Read();
        if (bans is null)
        {
            if (Elapsed >= _banFileWarning)
            {
                Log.Warn($"{Path.GetFileName(Bans.FilePath)} cannot be read, so no bans are being applied. Fix or remove the file.");
                _banFileWarning = Elapsed + 60;
            }
            return false;
        }
        if (!bans.TryGetValue(account, out var ban)) return false;
        if (!_banNotices.TryGetValue(account, out var next) || Elapsed >= next)
        {
            Log.Info($"Refused a login from {from}: account '{account}' is banned{(ban.Reason.Length > 0 ? $" ({ban.Reason})" : "")}.");
            _banNotices[account] = Elapsed + 30;
        }
        return true;
    }

    // ---- resets ---------------------------------------------------------------------------------------------------------

    private void HostReset(string argument)
    {
        var text = argument.Trim();
        var confirmed = text.EndsWith(" confirm", StringComparison.OrdinalIgnoreCase);
        var name = confirmed ? text[..^8].Trim() : text;
        if (_characters.Named(name) is not { } character)
        { Log.Info($"Host: no saved character named '{name}'."); return; }
        var was = $"level {character.Level}, {character.Items.Count} item(s), {character.Gold} gold, {character.Skills.Count} skill(s)";
        if (!confirmed)
        {
            Log.Info($"Host: 'reset {character.Name} confirm' starts {character.Name} again at level 1 with nothing ({was} now). " +
                     "A backup of the saved characters is made first.");
            return;
        }
        if (_clients.Values.FirstOrDefault(c => c.Playing == character) is { } online)
            Disconnect(online, "The host is resetting this character. You can log in again in a moment.");
        var (ok, message) = CharacterBackups.Make(_characters.FilePath, DateTime.Now);
        if (!ok) { Log.Warn($"Host: {message} {character.Name} was not reset."); return; }
        Log.Info(message);
        RemoveGroundItems(character.Id);
        RemoveDeathCorpses(character.Id);
        _characters.ResetProgress(character);
        Log.Info($"Host: reset {character.Name} (was {was}); it starts again at level 1 at its starting place. " +
                 "The backup above keeps it as it was.");
    }

    // ---- passwords (checked by the online bridge) -----------------------------------------------------------------------

    private void HostPasswordReset(string name)
    {
        if (AccountNamed(name) is not { } account)
        { Log.Info($"Host: no character or account named '{name}'."); return; }
        try
        {
            var had = Passwords.Reset(account, DateTimeOffset.Now);
            Log.Info($"Host: {(had ? "removed the password of" : "opened")} account '{account}': the next player who joins " +
                     "through your link with that account chooses its password.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { Log.Warn($"Host: could not change {Path.GetFileName(Passwords.FilePath)}: {ex.Message}"); }
    }
}
