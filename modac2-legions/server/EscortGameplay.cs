// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Escorts (0.4.52, the 1.0.00 list's "escort objectives"): a quest whose giver walks with the player to a place
/// (<see cref="QuestGoal.Escort"/>; <c>content/updates.json</c>: "type": "escort", "to": a place, "metres": how near). The giver
/// follows a few paces behind, round walls, rocks and trees like a creature (<see cref="CreaturePath"/>), at a walk: a player who
/// runs ahead is waited for. Brought within <see cref="HuntQuest.Radius"/> of the place, the escort is done and the giver waits
/// there to be spoken to (the hand-in), then goes home. A player who goes more than <see cref="LostDistance"/> ahead for
/// <see cref="LostSeconds"/>, dies or leaves the world loses the giver, who goes home; the quest stays taken, and speaking to the
/// giver again starts the walk again. One escort at a time per giver; creatures do not attack people. Kingsland's own rule: the
/// 2002 data has no escort quests.
/// </summary>
internal sealed partial class GameServer
{
    internal const float EscortStep = 2.0f, EscortStepSeconds = 0.5f, EscortKeep = 3.0f, LostDistance = 60f, LostSeconds = 30f, HomeAfterSeconds = 60f;

    private sealed class Escort
    {
        public required Connection Client;
        public required ulong CharacterId;
        public required HuntQuest Quest;
        public required WorldActor Giver;
        public required Placement Home;
        public float NextStep, LostSince = -1, ArrivedAt = -1, HomeAt = -1;
        public int DetourSide;
    }

    /// <summary>The escorts under way, by the giver's object id.</summary>
    private readonly Dictionary<ulong, Escort> _escorts = new();

    /// <summary>Starts (or starts again) the walk of an escort quest the character is on. False, and said, when the giver is busy.</summary>
    private bool StartEscort(Connection client, SavedCharacter character, HuntQuest quest, WorldActor giver)
    {
        if (_escorts.TryGetValue(giver.Id, out var busy))
        {
            if (busy.CharacterId == character.Id) return true;
            client.Send(Script2002.Chat($"{giver.Name} is already on the road with someone. Come back later."));
            return false;
        }
        _escorts[giver.Id] = new Escort { Client = client, CharacterId = character.Id, Quest = quest, Giver = giver, Home = giver.At, NextStep = Elapsed };
        client.Send(Script2002.Chat($"{giver.Name} falls in beside you: walk to {quest.DestinationName}, and {giver.Name} follows a few paces behind.", 8));
        Log.Info($"{character.Name} began escorting {giver.Name} to {quest.DestinationName}.");
        return true;
    }

    /// <summary>The escort the character is on with this giver, if any.</summary>
    private bool Escorting(SavedCharacter character, WorldActor giver) => _escorts.TryGetValue(giver.Id, out var e) && e.CharacterId == character.Id;

    /// <summary>Each tick: the givers follow their players, arrive, are lost, or go home.</summary>
    private void TickEscorts(float elapsed)
    {
        if (_world is null || _escorts.Count == 0) return;
        foreach (var (id, escort) in _escorts.ToArray())
        {
            var giver = escort.Giver;
            if (escort.HomeAt >= 0) { if (elapsed >= escort.HomeAt) SendGiverHome(id, escort); continue; }
            var client = escort.Client;
            var character = client.Playing;
            if (character is null || character.Id != escort.CharacterId || !_clients.Values.Contains(client))
            { SendGiverHome(id, escort); continue; }
            if (character.Health == 0)
            {
                client.Send(Script2002.Chat($"{giver.Name} flees back to town.", 8));
                SendGiverHome(id, escort); continue;
            }
            if (escort.ArrivedAt >= 0)
            {
                // Waiting at the place to be spoken to; not for ever.
                if (elapsed - escort.ArrivedAt >= HomeAfterSeconds) { client.Send(Script2002.Chat($"{giver.Name} has gone home.", 8)); SendGiverHome(id, escort); }
                continue;
            }
            var player = Position(character);
            var apart = WorldPopulation.Distance(giver.At, player);
            if (apart > LostDistance)
            {
                if (escort.LostSince < 0) { escort.LostSince = elapsed; client.Send(Script2002.Chat($"{giver.Name} has lost sight of you: wait, or go back.", 8)); }
                else if (elapsed - escort.LostSince >= LostSeconds)
                {
                    client.Send(Script2002.Chat($"{giver.Name} could not find you and went home. Speak to {giver.Name} there to set out again.", 8));
                    Log.Info($"{character.Name} lost {giver.Name} on the way to {escort.Quest.DestinationName}.");
                    SendGiverHome(id, escort); continue;
                }
            }
            else escort.LostSince = -1;
            if (elapsed >= escort.NextStep && apart > EscortKeep)
            {
                escort.NextStep = elapsed + EscortStepSeconds;
                var population = _world.Population;
                if (CreaturePath.Step(population.Surfaces, population.Dungeons, giver.At, player,
                    Math.Min(EscortStep, apart - EscortKeep + 0.5f), ref escort.DetourSide) is { } step)
                {
                    giver.At = step.At;
                    var half = step.Heading * MathF.PI / 255;
                    giver.Orientation = [MathF.Cos(half), 0, 0, -MathF.Sin(half)];
                    BroadcastCreaturePosition(giver, step.Heading);
                }
            }
            if (escort.Quest.Destination is { } goal && WorldPopulation.Distance(giver.At, goal) <= escort.Quest.Radius &&
                character.ActiveHunts.TryGetValue(escort.Quest.Id, out var progress))
            {
                progress.Kills = escort.Quest.Goal;
                escort.ArrivedAt = elapsed;
                _characters.Save();
                client.Send(Script2002.Chat($"{giver.Name} has arrived safely at {escort.Quest.DestinationName}. Speak to {giver.Name} to finish.", 8));
                Log.Info($"{character.Name} brought {giver.Name} to {escort.Quest.DestinationName}.");
            }
        }
    }

    /// <summary>After the hand-in: the giver lingers a moment, then goes home.</summary>
    private void FinishEscort(WorldActor giver)
    {
        if (_escorts.TryGetValue(giver.Id, out var escort)) escort.HomeAt = Elapsed + 5;
    }

    private void SendGiverHome(ulong id, Escort escort)
    {
        _escorts.Remove(id);
        var giver = escort.Giver;
        giver.At = escort.Home;
        BroadcastCreaturePosition(giver, escort.Home.Heading);
    }
}
