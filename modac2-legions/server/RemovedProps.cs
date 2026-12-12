// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Props the world leaves out of an area (1 December 2026, your "fix Cragstone: remove all unwanted props such as teaching stones,
/// turmoils, barrels, mine matters, from the area, from the game"). content/removed-props.json names, for each area, its outdoor
/// landblocks and the kinds of object (by name) that are taken out of them when the world is built: the captures of the 2002 world
/// had them standing about the ruins at Cragstone, thick as clutter. Only the kinds named go (the barrels there are creatures to
/// the server); a name not in the list stays.
/// An area's "keep" rows (11 December 2026, your "remove all the altar of turmoils but one in Cragstone / remove all the teaching
/// stones but 1 in Cragstone") each spare one object of a listed kind: the one standing nearest the row's spot (cell, x, y).
/// </summary>
internal static class RemovedProps
{
    internal sealed record Keep(string Kind, uint Cell, float X, float Y);
    internal sealed record Area(string Name, HashSet<uint> Landblocks, HashSet<string> Kinds)
    {
        public List<Keep> Keeps { get; init; } = [];
    }

    internal static List<Area> Load(string path)
    {
        var areas = new List<Area>();
        if (!File.Exists(path)) return areas;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (!document.RootElement.TryGetProperty("areas", out var list) || list.ValueKind != JsonValueKind.Array) return areas;
            foreach (var row in list.EnumerateArray())
            {
                var blocks = row.TryGetProperty("landblocks", out var b) && b.ValueKind == JsonValueKind.Array
                    ? b.EnumerateArray().Select(v => uint.TryParse((v.GetString() ?? "").Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                        System.Globalization.NumberStyles.HexNumber, null, out var block) && block <= 0xFFFF ? block : uint.MaxValue).Where(v => v != uint.MaxValue).ToHashSet()
                    : [];
                var kinds = row.TryGetProperty("remove", out var r) && r.ValueKind == JsonValueKind.Array
                    ? r.EnumerateArray().Select(v => v.GetString() ?? "").Where(v => v.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var keeps = new List<Keep>();
                if (row.TryGetProperty("keep", out var k) && k.ValueKind == JsonValueKind.Array)
                    foreach (var spare in k.EnumerateArray())
                    {
                        var kind = spare.TryGetProperty("name", out var kn) ? kn.GetString() ?? "" : "";
                        var cellText = spare.TryGetProperty("cell", out var kc) ? (kc.GetString() ?? "").Replace("0x", "", StringComparison.OrdinalIgnoreCase) : "";
                        if (kind.Length == 0 || !uint.TryParse(cellText, System.Globalization.NumberStyles.HexNumber, null, out var cell)
                            || !spare.TryGetProperty("x", out var kx) || !kx.TryGetSingle(out var x) || !spare.TryGetProperty("y", out var ky) || !ky.TryGetSingle(out var y))
                        {
                            Log.Warn($"Removed props: a keep row of content/removed-props.json needs name, cell, x and y ({spare.GetRawText()}); it is ignored.");
                            continue;
                        }
                        keeps.Add(new(kind, cell, x, y));
                    }
                if (blocks.Count > 0 && kinds.Count > 0)
                    areas.Add(new(row.TryGetProperty("name", out var n) ? n.GetString() ?? "an area" : "an area", blocks, kinds) { Keeps = keeps });
            }
        }
        catch (JsonException ex) { Log.Warn($"Removed props: content/removed-props.json could not be read ({ex.Message}); nothing is removed."); }
        return areas;
    }

    /// <summary>
    /// Takes the listed kinds out of the listed landblocks, but for the ones the keep rows spare; returns what went, by area and kind,
    /// with where each spared one stands.
    /// </summary>
    internal static List<(string Area, string Kind, int Count, List<WorldActor> Kept)> Apply(WorldPopulation population, IEnumerable<Area> areas)
    {
        var removed = new List<(string, string, int, List<WorldActor>)>();
        foreach (var area in areas)
        {
            var gone = population.Actors.Values
                .Where(a => !OutdoorGrid.IsIndoor(a.At.Cell) && area.Landblocks.Contains(a.At.Cell >> 16) && area.Kinds.Contains(NpcPopulation.Plain(a.Name)))
                .ToList();
            var kept = new List<WorldActor>();
            foreach (var keep in area.Keeps)
            {
                var spot = new Placement(keep.Cell, keep.X, keep.Y, 0, 0);
                var nearest = gone.Where(a => NpcPopulation.Plain(a.Name).Equals(keep.Kind, StringComparison.OrdinalIgnoreCase))
                    .Select(a => (Actor: a, Metres: WorldPopulation.GroundDistance(spot, a.At)))
                    .Where(t => float.IsFinite(t.Metres)).OrderBy(t => t.Metres).ThenBy(t => t.Actor.Id).FirstOrDefault();
                if (nearest.Actor is null) { Log.Warn($"Removed props: no {keep.Kind} in {area.Name} to keep near cell 0x{keep.Cell:X8} ({keep.X:0.0}, {keep.Y:0.0})."); continue; }
                gone.Remove(nearest.Actor);
                kept.Add(nearest.Actor);
            }
            foreach (var actor in gone) population.Actors.Remove(actor.Id);
            foreach (var group in gone.GroupBy(a => NpcPopulation.Plain(a.Name)))
                removed.Add((area.Name, group.Key, group.Count(), kept.Where(a => NpcPopulation.Plain(a.Name).Equals(group.Key, StringComparison.OrdinalIgnoreCase)).ToList()));
        }
        return removed;
    }
}
