// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Friends and family reaching each other (0.4.70, your "add to the social, friends/family list, to add other players in that
/// subject to a list, to telepathy eachother for meeting and for fun"). The 2002 Social panel has only its fellowship and
/// allegiance tabs, so the list lives in the chat as <c>@friends</c> and <c>@family</c> (FriendsGameplay.cs). Two characters who
/// each have the other on their list can:
/// <list type="bullet">
/// <item><c>@telepathy NAME MESSAGE</c>: speak in each other's mind wherever they are in the world;</item>
/// <item><c>@meet NAME</c>: ask to meet; <c>@meet accept</c> (within a minute) brings the asker to the one who accepts, and
/// <c>@meet decline</c> says no. Neither may be dead or fighting; the one who arrives has the arrival's 10 quiet seconds.</item>
/// </list>
/// Someone who has not put you on their own list hears nothing from you and cannot be asked to meet.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>Meeting requests by the one asked: who asked, and until when (server seconds) the request stands.</summary>
    private readonly Dictionary<ulong, (ulong From, float Until)> _meetRequests = new();

    internal const float MeetRequestSeconds = 60;

    /// <summary>Whether each has the other on their friends (or family) list.</summary>
    private static bool Mutual(SavedCharacter a, SavedCharacter b) =>
        a.Friends.Any(n => n.Equals(b.Name, StringComparison.OrdinalIgnoreCase)) && b.Friends.Any(n => n.Equals(a.Name, StringComparison.OrdinalIgnoreCase));

    private static bool IsFamily(SavedCharacter of, string name) => of.Family.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    private Connection? OnlineCharacter(string name) =>
        _clients.Values.FirstOrDefault(c => c.SceneReady && c.Playing is { } p && p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    private bool HandleTelepathyCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !(words[0].Equals("@telepathy", StringComparison.OrdinalIgnoreCase) || words[0].Equals("@tele", StringComparison.OrdinalIgnoreCase)) ||
            client.Playing is not { } character) return false;
        void Tell(string line) => client.Send(Script2002.Chat(line, 8));
        if (words.Length == 1)
        {
            var reachable = _clients.Values.Where(c => c != client && c.SceneReady && c.Playing is { } p && Mutual(character, p)).Select(c => c.Playing!.Name).OrderBy(n => n).ToList();
            Tell(reachable.Count == 0 ? "No friend or family member who has you on their list too is online. @telepathy NAME MESSAGE speaks in their mind."
                                      : $"Your thoughts reach: {string.Join(", ", reachable)}. @telepathy NAME MESSAGE speaks in their mind.");
            return true;
        }
        if (words.Length < 3) { Tell("Use @telepathy NAME MESSAGE."); return true; }
        if (OnlineCharacter(words[1]) is not { Playing: { } listener } other) { Tell($"{words[1]} is not in the world now."); return true; }
        if (listener == character) { Tell("Your own thoughts are already yours."); return true; }
        if (!Mutual(character, listener))
        { Tell($"{listener.Name} and you must each have the other on your friends or family list (@friends add NAME) for your thoughts to reach them."); return true; }
        var message = words[2].Trim();
        if (message.Length > 300) message = message[..300];
        var bond = IsFamily(listener, character.Name) ? "family" : "friend";
        other.Send(Script2002.Chat($"[Telepathy] {character.Name} ({bond}) speaks in your mind: {message}", 8));
        Tell($"[Telepathy] to {listener.Name}: {message}");
        Log.Info($"Telepathy: {character.Name} to {listener.Name}.");
        return true;
    }

    private bool HandleMeetCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || !words[0].Equals("@meet", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } character) return false;
        void Tell(string line) => client.Send(Script2002.Chat(line, 8));
        if (words.Length == 1) { Tell("@meet NAME asks a friend or family member to meet; they answer @meet accept or @meet decline."); return true; }
        var answer = words[1].ToLowerInvariant();
        if (answer is "accept" or "decline")
        {
            if (!_meetRequests.TryGetValue(character.Id, out var request) || request.Until < Elapsed)
            { _meetRequests.Remove(character.Id); Tell("Nobody is asking to meet you now."); return true; }
            var asker = _clients.Values.FirstOrDefault(c => c.SceneReady && c.Playing?.Id == request.From);
            if (words.Length == 3 && asker?.Playing is { } named && !named.Name.Equals(words[2].Trim(), StringComparison.OrdinalIgnoreCase))
            { Tell($"{words[2].Trim()} is not the one asking to meet you."); return true; }
            _meetRequests.Remove(character.Id);
            if (asker?.Playing is not { } traveller) { Tell("The one who asked to meet you has left the world."); return true; }
            if (answer == "decline")
            {
                asker.Send(Script2002.Chat($"{character.Name} cannot meet you now.", 8));
                Tell($"You let {traveller.Name} know you cannot meet now.");
                return true;
            }
            if (MeetBlocked(client, character, "you") is { } mine) { Tell(mine); return true; }
            if (MeetBlocked(asker, traveller, traveller.Name) is { } theirs) { Tell(theirs); asker.Send(Script2002.Chat($"{character.Name} accepted, but {theirs.Replace(traveller.Name, "you")}", 8)); return true; }
            var at = Position(character);
            Relocate(asker, at);
            asker.ProtectedUntil = Elapsed + CreatureAggression.ArrivalGrace;
            asker.Send(Script2002.Chat($"[Telepathy] {character.Name} draws you to their side.", 8));
            Tell($"[Telepathy] You draw {traveller.Name} to your side.");
            Log.Info($"Meeting: {traveller.Name} joined {character.Name} at cell 0x{at.Cell:X8} ({at.X:F1}, {at.Y:F1}, {at.Z:F1}).");
            return true;
        }
        if (OnlineCharacter(string.Join(' ', words[1..])) is not { Playing: { } friend } other) { Tell($"{string.Join(' ', words[1..])} is not in the world now."); return true; }
        if (friend == character) { Tell("You are already where you are."); return true; }
        if (!Mutual(character, friend))
        { Tell($"{friend.Name} and you must each have the other on your friends or family list (@friends add NAME) to meet this way."); return true; }
        if (MeetBlocked(client, character, "you") is { } blocked) { Tell(blocked); return true; }
        _meetRequests[friend.Id] = (character.Id, Elapsed + MeetRequestSeconds);
        other.Send(Script2002.Chat($"[Telepathy] {character.Name} ({(IsFamily(friend, character.Name) ? "family" : "friend")}) wishes to meet you. " +
                                   $"@meet accept brings them to your side; @meet decline says no (within {MeetRequestSeconds:0} seconds).", 8));
        Tell($"[Telepathy] You ask {friend.Name} to meet. They have {MeetRequestSeconds:0} seconds to answer.");
        return true;
    }

    /// <summary>Why a character cannot travel to or receive a meeting now, or null.</summary>
    private string? MeetBlocked(Connection client, SavedCharacter character, string who) =>
        character.Health == 0 ? $"{(who == "you" ? "You are" : who + " is")} dead."
        : client.Attacking || _world?.Population.Actors.Values.Any(a => a.IsCreature && a.Health > 0 && a.Attacker == character.Id) == true
            ? $"{(who == "you" ? "You are" : who + " is")} in a fight."
        : null;
}
