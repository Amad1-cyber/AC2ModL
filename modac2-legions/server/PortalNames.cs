// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Portals say where they lead (0.4.38, your "portals don't indicate above the 3D object where it goes"). The recorded route
/// portals carry no name of their own, so the game showed their definition's generic one. Each is now named for its
/// destination: the dungeon it leads into, the town it opens beside (within 600 m), or how far and which way the place lies
/// from the nearest town. The literal name replaces the definition's, which the game would otherwise show first. Portals
/// that already name their place (the halls' "Portal to …", a vault's own name) keep it.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>Once, when the world starts: every unnamed portal with a destination is named for it.</summary>
    private void NamePortals()
    {
        if (_world is null) return;
        var named = 0;
        foreach (var portal in _world.Population.Actors.Values.Where(a => a.IsPortal && a.Destination is not null))
        {
            if (portal.Name.Length > 0 && !portal.Name.Equals("Portal", StringComparison.OrdinalIgnoreCase)) continue;
            if (PlaceOf(portal.Destination!) is not { } place) continue;
            portal.Name = place.StartsWith("about ", StringComparison.Ordinal) ? $"Portal: {place}" : $"Portal to {place}";
            portal.NativeName = null;
            if (string.IsNullOrWhiteSpace(portal.Description))
                portal.Description = place.StartsWith("about ", StringComparison.Ordinal) ? $"Leads to a place {place}." : $"Leads to {place}.";
            named++;
        }
        Log.Info($"Portals: {named} recorded portal(s) named for where they lead.");
    }

    /// <summary>
    /// A destination's name: its dungeon's; else, above ground or in a building, the town within 600 m, or where it lies from
    /// the nearest town ("about 1.2 km north-east of Arwic"). Null for an unnamed underground place.
    /// </summary>
    private string? PlaceOf(Placement to)
    {
        if (_world!.Population.DungeonList.FirstOrDefault(d => d.Landblock == to.Cell >> 16) is { } dungeon) return dungeon.Name;
        if (WorldPopulation.DungeonLandblocks.Contains(to.Cell >> 16)) return null;
        var nearest = Events.Towns.Select(t => (Town: t, Distance: NpcLifeContent.Apart(to.Cell, to.X, to.Y, t.Cell, t.X, t.Y)))
            .OrderBy(t => t.Distance).FirstOrDefault();
        if (nearest.Town is not { } town) return null;
        if (nearest.Distance <= 600) return town.Name;
        var dx = to.X - town.X + ((int)(to.Cell >> 24) - (int)(town.Cell >> 24)) * OutdoorGrid.Block;
        var dy = to.Y - town.Y + ((int)((to.Cell >> 16) & 255) - (int)((town.Cell >> 16) & 255)) * OutdoorGrid.Block;
        return WorldEventsContent.Roughly(dx, dy, town.Name);
    }
}
