using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// A fellowship of players on this server. It lasts while it has members (it ends when the last one leaves or logs out),
/// like the 2002 game's own session fellowships. The founder leads; the leader invites, dismisses and can pass the lead.
/// </summary>
internal sealed class FellowshipGroup
{
    public const int MaxMembers = 9;
    public required string Name { get; init; }
    public bool Social { get; init; }
    public ulong Leader { get; set; }
    public List<Connection> Members { get; } = new();
    /// <summary>When each member joined (server time), for the game's fellowship panel.</summary>
    public Dictionary<ulong, double> JoinedAt { get; } = new();
    /// <summary>Open invitations: the invited character, and until when (server seconds).</summary>
    public Dictionary<ulong, float> Invites { get; } = new();
    /// <summary>What the panel last showed, so vitals are re-sent only when they changed.</summary>
    public string LastSnapshot { get; set; } = "";
}

internal sealed partial class GameServer
{
    private const float InviteSeconds = 60;
    /// <summary>Whether an invitation also opens the game's own dialog (on unless the host sets MODAC2_NATIVE_INVITE=off).</summary>
    private static bool NativeInvite => !string.Equals(Environment.GetEnvironmentVariable("MODAC2_NATIVE_INVITE"), "off", StringComparison.OrdinalIgnoreCase);
    /// <summary>Fellows within this distance of a kill share its experience (Kingsland's rule).</summary>
    private const float ShareDistance = 200;
    private float _nextFellowshipRefresh;

    /// <summary>Everyone in the fellowship sees who is in it now (and a member who left is told it is over for them).</summary>
    private void SendFellowship(FellowshipGroup group)
    {
        if (group.Members.Count == 0) return;
        var message = Social2002.Fellowship(group);
        foreach (var member in group.Members) member.Send(message);
        group.LastSnapshot = Snapshot(group);
    }

    private static string Snapshot(FellowshipGroup group) =>
        string.Join(";", group.Members.Select(m => m.Playing is { } c ? $"{c.Id}:{c.Level}:{c.Health}:{c.HealthCap}:{c.Vigor}:{c.VigorCap}" : ""));

    /// <summary>Every few seconds: fellows' health and vigor bars follow their changes.</summary>
    private void RefreshFellowships(float elapsed)
    {
        if (elapsed < _nextFellowshipRefresh) return;
        _nextFellowshipRefresh = elapsed + 5;
        foreach (var group in _clients.Values.Select(c => c.Fellowship).OfType<FellowshipGroup>().Distinct().ToList())
        {
            foreach (var expired in group.Invites.Where(i => elapsed >= i.Value).Select(i => i.Key).ToList())
            {
                group.Invites.Remove(expired);
                if (NativeInvite && _clients.Values.FirstOrDefault(c => c.Playing?.Id == expired && c.SceneReady) is { } late)
                    late.Send(Social2002.ExpireRecruitment(group.Leader));
            }
            if (group.Members.Count > 1 && Snapshot(group) != group.LastSnapshot) SendFellowship(group);
        }
    }

    private Connection? OnlinePlayer(string name) =>
        _clients.Values.FirstOrDefault(c => c.Playing?.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) == true && c.SceneReady);

    // ---- invitations ----------------------------------------------------------------------------------------------------

    private void InviteToFellowship(Connection client, Connection? target)
    {
        var character = client.Playing!;
        if (client.Fellowship is not { } group) { client.Send(Script2002.Chat("Create a fellowship first (the Fellowship panel).")); return; }
        if (group.Leader != character.Id) { client.Send(Script2002.Chat("Only the fellowship's leader can invite.")); return; }
        if (target?.Playing is not { } invited || target == client) { client.Send(Script2002.Chat("That player is not in the world.")); return; }
        if (target.Fellowship == group) { client.Send(Script2002.Chat($"{invited.Name} is already in {group.Name}.")); return; }
        if (target.Fellowship is not null) { client.Send(Script2002.Chat($"{invited.Name} already belongs to a fellowship.")); return; }
        if (group.Members.Count >= FellowshipGroup.MaxMembers) { client.Send(Script2002.Chat($"{group.Name} is full ({FellowshipGroup.MaxMembers} members).")); return; }
        group.Invites[invited.Id] = Elapsed + InviteSeconds;
        client.Send(Script2002.Chat($"You invite {invited.Name} to {group.Name}.", 8));
        target.Send(Script2002.Chat($"{character.Name} invites you to join the fellowship {group.Name}. Type @accept to join or @decline (for {InviteSeconds:0} seconds).", 8));
        // The game's own Accept and Decline dialog too (Social2002.RequestRecruitment); MODAC2_NATIVE_INVITE=off leaves it out.
        if (NativeInvite) target.Send(Social2002.RequestRecruitment(group.Name, character.Name, character.Id));
        Log.Info($"{character.Name} invited {invited.Name} to fellowship '{group.Name}'.");
    }

    /// <summary>The open invitation to this player, if any (the newest one).</summary>
    private FellowshipGroup? InvitationFor(Connection client) =>
        _clients.Values.Select(c => c.Fellowship).OfType<FellowshipGroup>().Distinct()
            .Where(g => g.Invites.TryGetValue(client.Playing!.Id, out var until) && Elapsed < until)
            .OrderByDescending(g => g.Invites[client.Playing!.Id]).FirstOrDefault();

    private void AnswerInvitation(Connection client, bool accept, bool fromDialog = false)
    {
        var character = client.Playing!;
        if (InvitationFor(client) is not { } group) { client.Send(Script2002.Chat("You have no fellowship invitation to answer.")); return; }
        group.Invites.Remove(character.Id);
        if (NativeInvite && !fromDialog) client.Send(Social2002.ExpireRecruitment(group.Leader)); // answered in the chat: the dialog goes
        var leader = group.Members.FirstOrDefault(m => m.Playing?.Id == group.Leader);
        if (!accept)
        {
            client.Send(Script2002.Chat($"You decline to join {group.Name}.", 8));
            leader?.Send(Script2002.Chat($"{character.Name} declines to join {group.Name}.", 8));
            return;
        }
        if (client.Fellowship is not null) { client.Send(Script2002.Chat("Leave your fellowship first.")); return; }
        if (group.Members.Count >= FellowshipGroup.MaxMembers) { client.Send(Script2002.Chat($"{group.Name} is full.")); return; }
        group.Members.Add(client);
        group.JoinedAt[character.Id] = WireTime;
        client.Fellowship = group;
        foreach (var member in group.Members.Where(m => m != client))
            member.Send(Script2002.Chat($"{character.Name} joins {group.Name}.", 8));
        client.Send(Script2002.Chat($"You join {group.Name}. Experience from kills is shared with fellows within {ShareDistance:0} m; @f MESSAGE speaks to them.", 8));
        SendFellowship(group);
        Log.Info($"{character.Name} joined fellowship '{group.Name}' ({group.Members.Count} members).");
    }

    // ---- leaving, dismissing, the lead -----------------------------------------------------------------------------------

    /// <summary>A member leaves (or is dismissed); the lead passes on if the leader goes; the last one out ends it.</summary>
    private void RemoveFromFellowship(Connection client, string? why = null)
    {
        if (client.Fellowship is not { } group) return;
        var character = client.Playing;
        group.Members.Remove(client);
        if (character is not null) group.JoinedAt.Remove(character.Id);
        client.Fellowship = null;
        client.Send(Script2002.Call(0x820C0028, []));
        if (why is not null) client.Send(Script2002.Chat(why, 8));
        if (group.Members.Count == 0)
        {
            Log.Info($"{character?.Name} left fellowship '{group.Name}'; its last member left, so it was dissolved.");
            return;
        }
        if (character is not null && group.Leader == character.Id)
        {
            var next = group.Members[0].Playing!;
            group.Leader = next.Id;
            foreach (var member in group.Members) member.Send(Script2002.Chat($"{next.Name} now leads {group.Name}.", 8));
        }
        foreach (var member in group.Members)
            member.Send(Script2002.Chat($"{character?.Name ?? "A member"} {(why is null ? "leaves" : "was dismissed from")} {group.Name}.", 8));
        SendFellowship(group);
        Log.Info($"{character?.Name} left fellowship '{group.Name}' ({group.Members.Count} members remain).");
    }

    /// <summary>The leader's disband ends the fellowship for everyone; anyone else's disband is a leave.</summary>
    private void DisbandFellowship(Connection client)
    {
        if (client.Fellowship is not { } group) { LeaveFellowship(client); return; }
        if (group.Leader != client.Playing?.Id) { RemoveFromFellowship(client); return; }
        foreach (var member in group.Members.ToList())
        {
            group.Members.Remove(member);
            member.Fellowship = null;
            member.Send(Script2002.Call(0x820C0028, []));
            if (member != client) member.Send(Script2002.Chat($"{client.Playing!.Name} disbanded {group.Name}.", 8));
        }
        Log.Info($"{client.Playing!.Name} disbanded fellowship '{group.Name}'.");
    }

    private void DismissFromFellowship(Connection client, Connection? target)
    {
        if (client.Fellowship is not { } group || group.Leader != client.Playing!.Id)
        { client.Send(Script2002.Chat("Only the fellowship's leader can dismiss.")); return; }
        if (target is null || target.Fellowship != group || target == client)
        { client.Send(Script2002.Chat("That player is not one of your fellows.")); return; }
        RemoveFromFellowship(target, $"{client.Playing.Name} dismissed you from {group.Name}.");
    }

    private void PassFellowshipLead(Connection client, Connection? target)
    {
        if (client.Fellowship is not { } group || group.Leader != client.Playing!.Id)
        { client.Send(Script2002.Chat("Only the fellowship's leader can pass the lead.")); return; }
        if (target?.Playing is not { } next || target.Fellowship != group || target == client)
        { client.Send(Script2002.Chat("That player is not one of your fellows.")); return; }
        group.Leader = next.Id;
        foreach (var member in group.Members) member.Send(Script2002.Chat($"{next.Name} now leads {group.Name}.", 8));
        SendFellowship(group);
        Log.Info($"{client.Playing.Name} passed the lead of '{group.Name}' to {next.Name}.");
    }

    // ---- shared experience ----------------------------------------------------------------------------------------------

    /// <summary>
    /// A kill's experience (Kingsland's rule): alone, the killer gets it all; in a fellowship, it is shared equally among the
    /// living fellows within <see cref="ShareDistance"/> m of the killer, with 10% more for each fellow beyond the first.
    /// </summary>
    /// <summary>A kill's experience to the killer and fellows nearby; returns what the killer was given.</summary>
    private uint AwardKillExperience(Connection client, SavedCharacter character, WorldActor actor)
    {
        var at = Position(character);
        var sharing = client.Fellowship?.Members.Where(m => m.Playing is { Health: > 0 } fellow && m.SceneReady &&
            (m == client || WorldPopulation.Distance(at, Position(fellow)) <= ShareDistance)).ToList() ?? [];
        // The creature's experience after the live world's balancing and any community event on now (LiveWorldGameplay.cs).
        var experience = KillExperience(actor);
        if (sharing.Count <= 1) return AwardExperience(client, character, experience);
        var total = experience * (1 + 0.1 * (sharing.Count - 1));
        var share = (uint)Math.Max(1, Math.Round(total / sharing.Count));
        uint own = 0;
        foreach (var fellow in sharing)
        {
            var given = AwardExperience(fellow, fellow.Playing!, share);
            if (fellow == client) own = given;
            else fellow.Send(Script2002.Chat($"You share {given} experience from {character.Name}'s defeat of {actor.Name}.", 8));
        }
        client.Send(Script2002.Chat($"Your fellowship shares the experience: {share} each for {sharing.Count} fellows.", 8));
        return own;
    }

    // ---- chat commands --------------------------------------------------------------------------------------------------

    private bool HandleFellowshipCommand(Connection client, string text)
    {
        var parts = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        var argument = parts.Length > 1 ? parts[1] : "";
        switch (parts[0].ToLowerInvariant())
        {
            case "@invite" when argument.Length > 0: InviteToFellowship(client, OnlinePlayer(argument)); return true;
            case "@accept": AnswerInvitation(client, true); return true;
            case "@decline": AnswerInvitation(client, false); return true;
            case "@dismiss" when argument.Length > 0: DismissFromFellowship(client, OnlinePlayer(argument)); return true;
            case "@lead" when argument.Length > 0: PassFellowshipLead(client, OnlinePlayer(argument)); return true;
            case "@f" or "@fellowship":
                if (client.Fellowship is not { } group) { client.Send(Script2002.Chat("You are not in a fellowship.")); return true; }
                if (argument.Length == 0)
                {
                    var leader = group.Members.FirstOrDefault(m => m.Playing?.Id == group.Leader)?.Playing?.Name ?? "?";
                    client.Send(Script2002.Chat($"{group.Name}: {string.Join(", ", group.Members.Select(m => m.Playing?.Name))}; led by {leader}. " +
                        "@f MESSAGE speaks to your fellows; the leader can @invite, @dismiss and @lead NAME.", 8));
                    return true;
                }
                foreach (var member in group.Members) member.Send(Script2002.Chat($"[{group.Name}] {client.Playing!.Name}: {argument}", 8));
                Log.Info($"Chat [{group.Name}]: {client.Playing!.Name}: {argument}");
                return true;
            default: return false;
        }
    }
}
