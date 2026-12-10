// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The Arwic start area (2 December 2026, your "remove the life stone from the Arwic area below by the first spawn, also remove those objects of forges and
/// acid type objects at the start area" and "remove these forges and springs"): where every new Human arrives is left clear of Kingsland's own crafting
/// objects. content/start-area.json sets how far the area reaches from the first spawn and whether the Crafting Hall of Arwic (its four Hall Forges, and the
/// Acid Spring and Lumber Camp that stand with them) and the Communal Forge beside the start's vendors are built; both are off. The forges beside the vendors of
/// the other towns, and the mining stones beside the wilderness camps, stay. <c>MODAC2_START_AREA_OBJECTS=1</c> (the replays set it) builds them again.
/// </summary>
internal static class StartArea
{
    /// <summary>Where a new Human arrives (Arwic).</summary>
    internal static readonly Placement Spawn = new(0x75B90031, 131.13126f, 13.535009f, 126.6f, 0);

    /// <summary>How far from the first spawn the area reaches (metres).</summary>
    internal static float Metres { get; private set; } = 160;
    /// <summary>Whether the Crafting Hall of Arwic and its gathering sites are built.</summary>
    internal static bool CraftingHall { get; private set; }
    /// <summary>Whether a Communal Forge stands beside the vendors inside the area.</summary>
    internal static bool CommunalForges { get; private set; }

    /// <summary>People of the start area's "authored gathering" who are left out (names, as content/start-area.json "removePeople" lists them).</summary>
    internal static HashSet<string> RemovedPeople { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Takes the people the file names out of the start area (2 December 2026, your "remove the army and the tumerok from that area as well, delete all of it"; answered "remove the
    /// unnamed crowd too"): the Gurog High Shaman, the Chief Mudlurk and the residents with nothing to give (Master, Foreman, Red, Vendor 20 ...) who stood about the first spawn.
    /// Only those within <see cref="Metres"/> of it and of those names go; a person who gives or takes a quest is never in the list. Returns what went.
    /// </summary>
    internal static int RemovePeople(WorldPopulation population)
    {
        if (RemovedPeople.Count == 0) return 0;
        var gone = population.Actors.Values.Where(a => a.IsNpc && RemovedPeople.Contains(NpcPopulation.Plain(a.Name)) && Near(a.At)).ToList();
        foreach (var actor in gone) population.Remove(actor.Id);
        if (gone.Count > 0) Log.Info($"Start area: {gone.Count} people left out: {string.Join(", ", gone.Select(a => NpcPopulation.Plain(a.Name)).Distinct().OrderBy(n => n))}.");
        return gone.Count;
    }

    internal static void Load(string path)
    {
        Metres = 160; CraftingHall = false; CommunalForges = false; RemovedPeople.Clear();
        try
        {
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                if (root.TryGetProperty("metres", out var m) && m.TryGetSingle(out var metres) && metres > 0) Metres = metres;
                CraftingHall = root.TryGetProperty("craftingHall", out var h) && h.ValueKind == JsonValueKind.True;
                CommunalForges = root.TryGetProperty("communalForges", out var f) && f.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("removePeople", out var people) && people.ValueKind == JsonValueKind.Array)
                    foreach (var name in people.EnumerateArray()) if (name.GetString() is { Length: > 0 } person) RemovedPeople.Add(person);
            }
        }
        catch (JsonException ex) { Log.Warn($"content/start-area.json could not be read ({ex.Message}); the start area is left clear."); }
        if (Environment.GetEnvironmentVariable("MODAC2_START_AREA_OBJECTS") == "1") { CraftingHall = true; CommunalForges = true; }
        Log.Info($"Start area: {Metres:0} m round the first spawn at Arwic; Crafting Hall {(CraftingHall ? "built" : "left out")}, Communal Forges beside its vendors {(CommunalForges ? "built" : "left out")}.");
    }

    /// <summary>Whether a place is inside the start area.</summary>
    internal static bool Near(Placement at) => WorldPopulation.Distance(Spawn, at) is var far && float.IsFinite(far) && far <= Metres;
}
