// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Props the world leaves out of an area (1 December 2026, your "fix Cragstone: remove all unwanted props such as teaching stones,
/// turmoils, barrels, mine matters, from the area, from the game"). content/removed-props.json names, for each area, its outdoor
/// landblocks and the kinds of object (by name) that are taken out of them when the world is built: the captures of the 2002 world
/// had them standing about the ruins at Cragstone, thick as clutter. Only the kinds named go (the barrels there are creatures to
/// the server); a name not in the list stays.
/// </summary>
internal static class RemovedProps
{
    internal sealed record Area(string Name, HashSet<uint> Landblocks, HashSet<string> Kinds);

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
                if (blocks.Count > 0 && kinds.Count > 0) areas.Add(new(row.TryGetProperty("name", out var n) ? n.GetString() ?? "an area" : "an area", blocks, kinds));
            }
        }
        catch (JsonException ex) { Log.Warn($"Removed props: content/removed-props.json could not be read ({ex.Message}); nothing is removed."); }
        return areas;
    }

    /// <summary>Takes the listed kinds out of the listed landblocks; returns what went, by area and kind.</summary>
    internal static List<(string Area, string Kind, int Count)> Apply(WorldPopulation population, IEnumerable<Area> areas)
    {
        var removed = new List<(string, string, int)>();
        foreach (var area in areas)
        {
            var gone = population.Actors.Values
                .Where(a => !OutdoorGrid.IsIndoor(a.At.Cell) && area.Landblocks.Contains(a.At.Cell >> 16) && area.Kinds.Contains(NpcPopulation.Plain(a.Name)))
                .ToList();
            foreach (var actor in gone) population.Actors.Remove(actor.Id);
            foreach (var group in gone.GroupBy(a => NpcPopulation.Plain(a.Name)))
                removed.Add((area.Name, group.Key, group.Count()));
        }
        return removed;
    }
}
