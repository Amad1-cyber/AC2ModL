using System.Globalization;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    /// <summary>Find nearby NPCs, or search the whole NPC roster by name. Available to ordinary players.</summary>
    private bool HandleNpcCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (!command.Equals("@npcs", StringComparison.OrdinalIgnoreCase) && !command.StartsWith("@npcs ", StringComparison.OrdinalIgnoreCase)) return false;
        if (_world is null || client.Playing is not { } character) return true;
        var name = command.Length > 5 ? command[5..].Trim() : "";
        var at = Position(character);
        var matches = _world.Population.Actors.Values.Where(a => a.IsNpc && (name.Length == 0 || a.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
            .Select(a => (Actor: a, Distance: WorldPopulation.Distance(at, a.At)))
            .Where(p => name.Length > 0 || p.Distance <= 180)
            .OrderBy(p => p.Distance).ThenBy(p => p.Actor.Name).Take(6).ToArray();
        if (matches.Length == 0) client.Send(Script2002.Chat(name.Length > 0 ? $"No NPC matches \"{name}\"." : "No NPCs are nearby. Gathering areas are beside Arwic and the Lugian halls; use @npcs NAME to search.", 8));
        foreach (var (actor, distance) in matches)
        {
            var place = actor.NpcOrigin.StartsWith("authored gathering near ") ? actor.NpcOrigin[24..] : "";
            var where = float.IsFinite(distance) ? $"{distance.ToString("0", CultureInfo.InvariantCulture)} m away" : "in another area";
            if (float.IsFinite(distance) && OutdoorGrid.IsOutdoor(at.Cell) && OutdoorGrid.IsOutdoor(actor.At.Cell))
            {
                var dx = actor.At.X - at.X + ((int)(actor.At.Cell >> 24) - (int)(at.Cell >> 24)) * OutdoorGrid.Block;
                var dy = actor.At.Y - at.Y + ((int)((actor.At.Cell >> 16) & 255) - (int)((at.Cell >> 16) & 255)) * OutdoorGrid.Block;
                if (distance >= 5) where += " to the " + WorldEventsContent.Compass(dx, dy);
            }
            client.Send(Script2002.Chat($"{actor.Name}: {where}{(place.Length > 0 ? $", near {place}" : "")}." +
                (actor.StoreOffers.Count > 0 ? " Double-click to shop; @shop lists stock." : " Select and double-click to talk; @topics lists subjects."), 8));
        }
        return true;
    }
}
