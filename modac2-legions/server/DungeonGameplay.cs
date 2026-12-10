// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    /// <summary>
    /// <c>@dungeons</c>: the dungeons that suit the player's level best, with where their nearest hall portal stands;
    /// <c>@dungeons NAME</c> searches them all, and names who gives the quests for each one's warden. Available to every player.
    /// </summary>
    private bool HandleDungeonCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (!command.Equals("@dungeons", StringComparison.OrdinalIgnoreCase) && !command.StartsWith("@dungeons ", StringComparison.OrdinalIgnoreCase)) return false;
        if (_world is null || client.Playing is not { } character) return true;
        var dungeons = _world.Population.DungeonList;
        if (dungeons.Count == 0) { client.Send(Script2002.Chat("No dungeon portals are set up (content/dungeons.json).")); return true; }
        var name = command.Length > 9 ? command[9..].Trim() : "";
        var chosen = (name.Length > 0
                ? dungeons.Where(d => d.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                : dungeons.Where(d => PlayerProgression.Reachable(d.Entrances[0].Portal.RequiredLevel) <= character.Level || (d.LocalEntrance is { } le && PlayerProgression.Reachable(le.RequiredLevel) <= character.Level))
                    .OrderBy(d => Math.Abs((long)d.TypicalLevel - character.Level)).ThenBy(d => d.TypicalLevel))
            .Take(8).ToList();
        if (chosen.Count == 0)
        {
            client.Send(Script2002.Chat(name.Length > 0 ? $"No dungeon matches \"{name}\"." : "No dungeon is open to your level yet.", 8));
            return true;
        }
        if (name.Length == 0)
            client.Send(Script2002.Chat($"{dungeons.Count} dungeons have portals in the halls beside {string.Join(" and ", dungeons[0].Entrances.Select(e => e.Hall))}. " +
                                        "These suit your level best (@dungeons NAME searches them all):", 8));
        var at = Position(character);
        foreach (var dungeon in chosen)
        {
            var (hall, portal) = dungeon.Entrances.OrderBy(e => WorldPopulation.Distance(at, e.Portal.At) is var d && float.IsFinite(d) ? d : float.MaxValue).First();
            var distance = WorldPopulation.Distance(at, portal.At);
            var where = $"its portal stands in the hall beside {hall}";
            if (float.IsFinite(distance) && OutdoorGrid.IsOutdoor(at.Cell))
            {
                var dx = portal.At.X - at.X + ((int)(portal.At.Cell >> 24) - (int)(at.Cell >> 24)) * OutdoorGrid.Block;
                var dy = portal.At.Y - at.Y + ((int)((portal.At.Cell >> 16) & 255) - (int)((at.Cell >> 16) & 255)) * OutdoorGrid.Block;
                where += distance < 5 ? ", right here" : $", {distance.ToString("0", CultureInfo.InvariantCulture)} m to the {WorldEventsContent.Compass(dx, dy)}";
            }
            // As the dungeon is now (its rooms filled since 1.0.00, its warden made an Elder): its creatures where they live.
            var living = _world.Population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.SpawnAt.Cell >> 16 == dungeon.Landblock &&
                                                                    OutdoorGrid.IsIndoor(a.SpawnAt.Cell) && a.WardenOf is null).Select(a => a.Level).Order().ToList();
            var (low, high, typical) = living.Count > 0 ? (living[0], living[^1], living[living.Count / 2]) : (dungeon.MinLevel, dungeon.MaxLevel, dungeon.TypicalLevel);
            var levels = high > low ? $"levels {low}-{high}, mostly {typical}" : $"level {low}";
            var count = living.Count + (_wardens.ContainsKey(dungeon.Landblock) ? 1 : 0);
            var local = "";
            if (dungeon.LocalEntrance is { } entrance)
            {
                var (north, east) = MapCoordinates(entrance.At);
                local = $" Local entrance at {FormatMapCoordinates(north, east)}, level {entrance.RequiredLevel}+.";
            }
            client.Send(Script2002.Chat($"{char.ToUpperInvariant(dungeon.Name[0])}{dungeon.Name[1..]}: {levels}, {(count > 0 ? count : dungeon.Creatures)} creature(s); {where}.{local}{WardenLine(dungeon.Landblock)}", 8));
            // Searched for by name: the quests that send someone after its warden, and who gives them (the Hovel's Kill the Filthking).
            var wanted = name.Length == 0 ? [] : _world.Population.HuntQuests
                .Where(q => q.Kind == QuestGoal.Warden && q.Dungeon.Equals(dungeon.Name, StringComparison.OrdinalIgnoreCase))
                .Select(q => (q.Title, Giver: _world.Population.Actors.Values.FirstOrDefault(a => a.IsNpc && WorldPopulation.NpcIdentity(a) == q.Npc)?.Name))
                .Where(q => q.Giver is not null).Select(q => $"{q.Title}, from {q.Giver}").Distinct().ToList();
            if (wanted.Count > 0) client.Send(Script2002.Chat($"Quests for its warden: {string.Join("; ", wanted)}.", 8));
        }
        return true;
    }
}
