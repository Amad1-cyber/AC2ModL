// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Lifestones Kingsland adds to the 2002 world (0.4.67, your "add a lifestone to the Arwic start point for newbies so making that
/// about 3 life stones in the area"): content/lifestones.json names where; each is a copy of the world's own lifestone (the
/// captured object's entity, model and type, so it binds, recalls and draws like every other), stood on the ground there. The
/// first stands beside the Arwic start, where every new Human arrives, whose nearest lifestones were 192 m and 424 m away.
/// A row's "movedFrom" (x, y in the same landblock) is where it stood before: characters bound there are bound to it again where
/// it stands now (<see cref="Moves"/>, GameServer.RebindMovedLifestones), since a binding keeps the spot one stood on.
/// </summary>
internal static class AddedLifestones
{
    /// <summary>The lifestones moved by content/lifestones.json: where each stood (landblock, x, y) and where it stands now.</summary>
    internal static List<(uint Block, float X, float Y, Placement Now)> Moves { get; } = new();

    /// <summary>
    /// Where an added lifestone stood (landblock, x, y) and is no longer (2 December 2026, your "remove the life stone from the Arwic area below by the first
    /// spawn"): characters bound there are bound again beside the nearest lifestone left (GameServer.RebindMovedLifestones).
    /// </summary>
    internal static List<(uint Block, float X, float Y)> Removed { get; } = new();

    /// <summary>The added lifestones' identities: 0x8140000000F00001 on (the captures' own lifestones are 0x81400000000000xx).</summary>
    private const ulong FirstId = 0x8140000000F00001;

    internal static int Place(WorldPopulation population, string path)
    {
        if (!File.Exists(path)) return 0;
        Removed.Clear();
        // The world's own lifestone, as the captures placed it: what each new one copies.
        if (population.Actors.Values.FirstOrDefault(a => a.IsLifestone) is not { } model)
        { Log.Warn("content/lifestones.json: the world has no lifestone to copy, so none is added."); return 0; }
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (document.RootElement.TryGetProperty("removed", out var gone) && gone.ValueKind == JsonValueKind.Array)
            foreach (var row in gone.EnumerateArray())
                Removed.Add((Convert.ToUInt32((row.GetProperty("landblock").GetString() ?? "0").Replace("0x", ""), 16), row.GetProperty("x").GetSingle(), row.GetProperty("y").GetSingle()));
        var placed = new List<string>();
        var index = 0;
        foreach (var row in document.RootElement.GetProperty("lifestones").EnumerateArray())
        {
            var id = FirstId + (ulong)index++;
            var name = row.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var block = Convert.ToUInt32((row.GetProperty("landblock").GetString() ?? "0").Replace("0x", ""), 16);
            var x = row.GetProperty("x").GetSingle(); var y = row.GetProperty("y").GetSingle();
            var heading = row.TryGetProperty("heading", out var h) ? (byte)h.GetInt32() : (byte)0;
            if (population.Actors.ContainsKey(id)) { Log.Warn($"content/lifestones.json: 0x{id:X16} is taken; {name} is left out."); continue; }
            var spot = new Placement(OutdoorGrid.CellAt(block, x, y), x, y, 0, heading);
            if ((population.Surfaces.NearestGround(spot) ?? population.Surfaces.Ground(spot)) is not { } ground)
            { Log.Warn($"content/lifestones.json: no ground is known at {name} (landblock 0x{block:X4}, {x:0.0}, {y:0.0}); it is left out."); continue; }
            var half = heading * MathF.PI / 255;
            population.Add(new WorldActor
            {
                Id = id, Entity = model.Entity, Visual = model.Visual, Type = model.Type, Name = model.Name, NativeName = model.NativeName,
                At = ground with { Heading = heading }, SpawnAt = ground with { Heading = heading }, Scale = model.Scale,
                Orientation = [MathF.Cos(half), 0, 0, -MathF.Sin(half)], Description = model.Description,
            });
            placed.Add($"{name} (cell 0x{ground.Cell:X8}, {ground.X:0.0}, {ground.Y:0.0}, {ground.Z:0.0})");
            if (row.TryGetProperty("movedFrom", out var from))
                Moves.Add((block, from.GetProperty("x").GetSingle(), from.GetProperty("y").GetSingle(), ground with { Heading = heading }));
        }
        if (placed.Count > 0) Log.Info($"Lifestones: {placed.Count} added by content/lifestones.json: {string.Join("; ", placed)}.");
        return placed.Count;
    }
}
