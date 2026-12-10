namespace MODAC2.Server;

/// <summary>
/// Friends (0.4.47, the 1.0.00 list's "friends"): a character keeps a list of other characters by name. <c>@friends</c>
/// lists them with who is online now; <c>@friends add NAME</c> and <c>@friends remove NAME</c> change it. A character on
/// someone's list who enters the world (not a portal trip or a recall, the first arrival) or leaves it is announced to them.
/// The list is saved with the character; at most <see cref="MaxFriends"/> names.
/// </summary>
internal sealed partial class GameServer
{
    internal const int MaxFriends = 50;

    private bool HandleFriendsCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        // @family (0.4.70): the same list, its names marked as family; @family add NAME puts them on it as family.
        var family = words.Length > 0 && words[0].Equals("@family", StringComparison.OrdinalIgnoreCase);
        if (words.Length == 0 || !(family || words[0].Equals("@friends", StringComparison.OrdinalIgnoreCase)) || client.Playing is not { } character) return false;
        void Tell(string line) => client.Send(Script2002.Chat(line, 8));
        if (!family && words.Length == 2 && words[1].Equals("panel", StringComparison.OrdinalIgnoreCase))
        {
            Tell("The 2002 client has no native friends list. Open MOD-AC2S Player > Messenger for your account friends and messages.");
            return true;
        }
        if (words.Length == 1)
        {
            var shown = family ? character.Family : character.Friends;
            if (shown.Count == 0) { Tell(family ? "Your family list is empty. @family add NAME adds a character." : "Your friends list is empty. @friends add NAME adds a character."); return true; }
            var online = OnlineNames();
            Tell($"{(family ? "Family" : "Friends and family")} ({shown.Count}): " + string.Join(", ", shown.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(name => $"{name} ({(character.Family.Contains(name, StringComparer.OrdinalIgnoreCase) && !family ? "family, " : "")}{(online.Contains(name) ? "online" : "offline")})")) +
                ". @telepathy NAME MESSAGE speaks to them; @meet NAME asks to meet.");
            return true;
        }
        var command = family ? "@family" : "@friends";
        if (words.Length < 3 || !(words[1].Equals("add", StringComparison.OrdinalIgnoreCase) || words[1].Equals("remove", StringComparison.OrdinalIgnoreCase)))
        { Tell($"Use {command}, {command} add NAME or {command} remove NAME." + (family ? "" : " Use MOD-AC2S Player > Messenger for your account friends and messages.")); return true; }
        var wanted = words[2].Trim();
        if (words[1].Equals("remove", StringComparison.OrdinalIgnoreCase))
        {
            var listed = (family ? character.Family : character.Friends).FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (listed is null) { Tell($"{wanted} is not on your {(family ? "family" : "friends")} list."); return true; }
            // Off the family list they stay a friend; off the friends list they are off both.
            character.Family.RemoveAll(n => n.Equals(listed, StringComparison.OrdinalIgnoreCase));
            if (!family) character.Friends.Remove(listed);
            _characters.Save();
            Tell(family ? $"{listed} is no longer marked as family (still a friend; @friends remove {listed} takes them off)." : $"{listed} is no longer on your friends list.");
            return true;
        }
        if (family && character.Friends.FirstOrDefault(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } friendAlready)
        {
            if (character.Family.Contains(friendAlready, StringComparer.OrdinalIgnoreCase)) { Tell($"{friendAlready} is already family."); return true; }
            character.Family.Add(friendAlready); _characters.Save();
            Tell($"{friendAlready} is now family ({(OnlineNames().Contains(friendAlready) ? "online now" : "offline")}).");
            return true;
        }
        var known = _characters.All.FirstOrDefault(c => c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (known is null) { Tell($"There is no character named {wanted} in this world."); return true; }
        if (known.Id == character.Id) { Tell("You cannot add yourself."); return true; }
        if (character.Friends.Any(n => n.Equals(known.Name, StringComparison.OrdinalIgnoreCase))) { Tell($"{known.Name} is already on your friends list."); return true; }
        if (character.Friends.Count >= MaxFriends) { Tell($"Your friends list is full ({MaxFriends}); remove someone first."); return true; }
        character.Friends.Add(known.Name);
        if (family) character.Family.Add(known.Name);
        _characters.Save();
        Tell($"{known.Name} is now on your {(family ? "family" : "friends")} list ({(OnlineNames().Contains(known.Name) ? "online now" : "offline")})." +
             (known.Friends.Any(n => n.Equals(character.Name, StringComparison.OrdinalIgnoreCase)) ? " You have each other: @telepathy and @meet reach them."
                                                                                                    : $" Once {known.Name} adds you too, @telepathy and @meet reach them."));
        return true;
    }

    private HashSet<string> OnlineNames() =>
        _clients.Values.Where(c => c.SceneReady && c.Playing is not null).Select(c => c.Playing!.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tells everyone who has <paramref name="character"/> on their list that it came online or went offline.</summary>
    private void AnnounceToFriends(Connection client, SavedCharacter character, bool online)
    {
        foreach (var other in _clients.Values.Where(c => c != client && c.SceneReady && c.Playing is { } listener &&
                     listener.Friends.Any(n => n.Equals(character.Name, StringComparison.OrdinalIgnoreCase))))
        {
            other.Send(Script2002.Chat($"Your {(other.Playing!.Family.Any(n => n.Equals(character.Name, StringComparison.OrdinalIgnoreCase)) ? "family member" : "friend")} " +
                                       $"{character.Name} {(online ? "is now online" : "has gone offline")}.", 8));
        }
    }
}
