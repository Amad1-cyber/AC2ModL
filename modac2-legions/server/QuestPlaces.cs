// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text.Json;
using AC2RE.Definitions;
using StringInfo = AC2RE.Definitions.StringInfo;

namespace MODAC2.Server;

/// <summary>
/// The people and the objective points of the 2002 quests, at their places (2 December 2026, your "restore all quests of the world and its lands to
/// add back all NPC's and OBJECTIVE points (whether it be a prop/static mesh/object/3d model ...)"). <c>content/quest-places.json</c> names each
/// by the places the 2002 game's own journals and the old guides give: map coordinates ("the Warder's Hideout at 20.6 N, 14.0 E"). A row is one of
/// <list type="bullet">
/// <item><b>an installed object the captures never placed</b> (<c>"entity"</c>): the game's own definition (the Cauldron of Tanacha), with its own
/// model, name and words, stood on the ground there;</item>
/// <item><b>a person moved</b> (<c>"move": true</c>): the one of that name, nearest <c>"from"</c> when several are, to where the quest has them
/// (the Warder Captain stood with the traders at the Lugian halls);</item>
/// <item><b>a person added</b> (<c>"copyOf"</c>): another of that name with an identity of their own (<c>"identity"</c>), so the quests they give are theirs
/// alone (the Warder Corporal of the Isle of Tears);</item>
/// <item><b>an objective point</b> (<c>"look"</c>): a thing to find and double-click (a potion chest or a windmill repair station),
/// drawn with the model of a placed object or an installed visual ID, named and told as the
/// row says, immobile like a teaching stone.</item>
/// </list>
/// A place uses map coordinates, indoor cell coordinates, or a reachable floor in a named dungeon landblock.
/// </summary>
internal static class QuestPlaces
{
    internal const string Origin = "quest-places.json";
    /// <summary>The ids of what a row adds: 0x8140D8 and up (the captures' own are 0x8140xx, Kingsland's lifestones 0x8140F0, props 0x8140FB).</summary>
    private const ulong FirstId = 0x8140D80000000000UL;
    /// <summary>The identities of the objective points and people added (a person added by "identity" has their own).</summary>
    private const uint FirstIdentity = 0x4CF20000;

    /// <summary>What was placed, for the checks and the log: name, map place, how.</summary>
    internal static List<(string Name, string Place, string How)> Done { get; } = new();

    /// <summary>The wiki's people and objective points (2 December 2026), beside quest-places.json: rows of the same kinds, their ids carrying on from its.</summary>
    internal const string WikiFile = "wiki-places.json";

    internal static int Place(WorldPopulation population, string path, DatReader portal, Func<StringInfo?, string> resolve)
    {
        Done.Clear();
        var index = 0;
        var files = new List<string>();
        if (File.Exists(path)) files.Add(Path.GetFileName(path));
        PlaceFile(population, path, portal, resolve, ref index);
        var wiki = Path.Combine(Path.GetDirectoryName(path) ?? "", WikiFile);
        if (File.Exists(wiki)) files.Add(WikiFile);
        PlaceFile(population, wiki, portal, resolve, ref index);
        if (Done.Count > 0)
            Log.Info($"Quest places: {Done.Count} people and objective points set by {string.Join(" and ", files.Select(f => "content/" + f))}: {string.Join("; ", Done.Take(40).Select(d => $"{d.Name} {d.How} at {d.Place}"))}{(Done.Count > 40 ? $"; and {Done.Count - 40} more" : "")}.");
        return Done.Count;
    }

    private static void PlaceFile(WorldPopulation population, string path, DatReader portal, Func<StringInfo?, string> resolve, ref int index)
    {
        var file = "content/" + Path.GetFileName(path);
        if (!File.Exists(path)) return;
        JsonDocument document;
        try { document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (Exception ex) when (ex is JsonException or IOException)
        { Log.Warn($"{file} could not be read ({ex.Message}); no quest places are added from it."); return; }
        using var _ = document;
        // "items": installed item definitions the quests use (the Broth of Tanacha's five ingredients), made available to corpses and packs.
        if (document.RootElement.TryGetProperty("items", out var itemRows) && itemRows.ValueKind == JsonValueKind.Array)
        {
            var known = new List<string>();
            foreach (var entry in itemRows.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : ""))
            {
                var entity = WorldPopulation.Hex(entry);
                if (entity != 0 && population.InstalledItem(portal, entity, resolve) is { } installed) known.Add(installed.Name);
                else Log.Warn($"{file}: the installed data has no item {entry} the game draws, so the quests that name it fall back to a token.");
            }
            if (known.Count > 0) Log.Info($"Quest items: {string.Join(", ", known)} (the game's own definitions, for the quests' corpses and packs).");
        }
        if (!document.RootElement.TryGetProperty("places", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
        static string S(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static float F(JsonElement e, string key, float fallback) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f) ? f : fallback;
        foreach (var row in rows.EnumerateArray())
        {
            var name = S(row, "name").Trim();
            if (name.Length == 0) continue;
            var heading = (byte)Math.Clamp(F(row, "heading", 0), 0, 255);
            if (Spot(population, row, heading, out var why) is not { } at)
            {
                // A dungeon this world does not have yet (its update has not arrived: a world on an earlier date) is no mistake of the content.
                if (why.StartsWith("the dungeon has no installed entrance", StringComparison.Ordinal)) Log.Info($"{file}: {name} waits: {why} in this world.");
                else Log.Warn($"{file}: {name} is left out: {why}.");
                continue;
            }
            var (north, east) = GameServer.MapCoordinates(at);
            var where = OutdoorGrid.IsIndoor(at.Cell) ? $"cell 0x{at.Cell:X8}" : GameServer.FormatMapCoordinates(north, east);
            var half = heading * MathF.PI / 255;
            float[] turned = [MathF.Cos(half), 0, 0, -MathF.Sin(half)];
            var id = FirstId + (ulong)index++;
            var text = S(row, "text");
            WorldActor? made = null; string how;

            if (row.TryGetProperty("move", out var move) && move.ValueKind == JsonValueKind.True)
            {
                var same = population.Actors.Values.Where(a => a.IsNpc && NpcPopulation.Plain(a.Name).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                WorldActor? one = null;
                if (row.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.Object && GameServer.FromMapCoordinates(F(from, "north", 0), F(from, "east", 0)) is { } origin)
                    one = same.MinBy(a => { var d = WorldPopulation.Distance(origin, a.At); return float.IsFinite(d) ? d : float.MaxValue; });
                one ??= same.MinBy(a => a.Id);
                if (one is null) { Log.Warn($"{file}: no {name} is placed to move, so it is left out."); continue; }
                population.Remove(one.Id);
                one.At = at; one.SpawnAt = at; one.Orientation = turned;
                one.NpcOrigin = Origin;
                if (text.Length > 0) one.Description = text;
                population.Add(one);
                how = "moved";
            }
            else if (S(row, "copyOf") is { Length: > 0 } copyOf)
            {
                uint sourceEntity = copyOf.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    && uint.TryParse(copyOf.AsSpan(2), NumberStyles.HexNumber, null, out var parsed) ? parsed : 0;
                var model = population.Actors.Values.Where(a => a.IsNpc && (sourceEntity != 0
                    ? WorldPopulation.NpcIdentity(a) == sourceEntity
                    : NpcPopulation.Plain(a.Name).Equals(copyOf, StringComparison.OrdinalIgnoreCase))).MinBy(a => a.Id);
                if (model is null) { Log.Warn($"{file}: no {copyOf} is placed to copy, so {name} is left out."); continue; }
                made = model.CraftCopy();
                made.Id = id; made.Name = name; made.At = at; made.SpawnAt = at; made.Orientation = turned;
                made.NativeName = null;
                made.NpcSourceEntity = S(row, "identity") is { Length: > 0 } identity ? WorldPopulation.Hex(identity) : FirstIdentity + (uint)index;
                made.NpcOrigin = Origin;
                if (text.Length > 0) made.Description = text;
                // A row with "topics" (even an empty list) gives the person words of their own: the model's recovered conversation is that person's story, not theirs.
                if (row.TryGetProperty("topics", out var own) && own.ValueKind == JsonValueKind.Array)
                    made.Topics = own.EnumerateArray().Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "").Where(t => t.Length > 0).ToList();
                how = "added";
            }
            else if (S(row, "entity") is { Length: > 0 } entityText)
            {
                var entity = WorldPopulation.Hex(entityText);
                var existing = population.Actors.Values.Where(a => a.IsNpc && WorldPopulation.NpcIdentity(a) == entity).ToList();
                if (existing.Count > 0)
                {
                    // Already placed (a capture saw it): moved to the place the quest names, the one nearest it.
                    var one = existing.MinBy(a => { var d = WorldPopulation.Distance(at, a.At); return float.IsFinite(d) ? d : float.MaxValue; })!;
                    population.Remove(one.Id);
                    one.At = at; one.SpawnAt = at; one.Orientation = turned;
                    one.NpcOrigin = Origin;
                    if (text.Length > 0) one.Description = text;
                    population.Add(one);
                    how = "moved";
                }
                else
                {
                    made = NpcPopulation.NativeObject(portal, entity, at, resolve, out var problem);
                    if (made is null) { Log.Warn($"{file}: {name} (0x{entity:X8}) is left out: {problem}."); continue; }
                    made.Id = id; made.NpcSourceEntity = entity; made.NpcOrigin = Origin; made.NpcRole = "native"; made.Orientation = turned;
                    if (text.Length > 0) made.Description = text;
                    if (name != made.Name && !name.Equals(NpcPopulation.Plain(made.Name), StringComparison.OrdinalIgnoreCase))
                        Log.Warn($"{file}: 0x{entity:X8} is the game's '{made.Name}', not '{name}'; it stands as the game names it.");
                    how = "placed";
                }
            }
            else if (S(row, "look") is { Length: > 0 } look)
            {
                // An objective point: the model of an installed object or item, a name and words of the quest's own.
                var model = population.Actors.Values.Where(a => !a.IsCreature && a.Visual != 0 && a.Name.Equals(look, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Id);
                var visual = model?.Visual ?? 0;
                if (visual == 0 && look.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    && uint.TryParse(look.AsSpan(2), NumberStyles.HexNumber, null, out var visualId)
                    && visualId >> 24 == 0x1F && portal.contains(new DataId(visualId))) visual = visualId;
                if (visual == 0) { Log.Warn($"{file}: no installed '{look}' to draw {name} with, so it is left out."); continue; }
                made = new WorldActor
                {
                    Id = id, Entity = NpcPopulation.CompatibleEntity, Visual = visual, Type = 0x2004F, Name = name, At = at, SpawnAt = at, Orientation = turned,
                    Scale = F(row, "scale", model?.Scale ?? 1), RebuiltNpc = true, NpcSourceEntity = FirstIdentity + (uint)index, NpcOrigin = Origin, NpcRole = "point",
                    Description = text.Length > 0 ? text : "Something the quest asks you to find.",
                };
                how = "drawn like " + look;
            }
            else { Log.Warn($"{file}: {name} is left out: it needs one of move, copyOf, entity or look."); continue; }

            if (made is not null) population.Add(made);
            Done.Add((name, where, how));
        }
    }

    /// <summary>A row's place on the ground: its map coordinates (the land's height from the installed terrain) or its cell, x, y and z (a room's floor).</summary>
    private static Placement? Spot(WorldPopulation population, JsonElement row, byte heading, out string why)
    {
        why = "";
        static float F(JsonElement e, string key, float fallback) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f) ? f : fallback;
        if (row.TryGetProperty("dungeon", out var dungeonText) && dungeonText.ValueKind == JsonValueKind.String)
        {
            var block = WorldPopulation.Hex(dungeonText.GetString());
            var dungeon = population.DungeonList.FirstOrDefault(d => d.Landblock == block);
            if (dungeon is null) { why = "the dungeon has no installed entrance"; return null; }
            var distances = population.Dungeons.WalkingDistances(dungeon.Inside.Cell);
            var floors = population.Surfaces.RoomFloors(block, roofedOnly: true)
                .Where(p => distances.ContainsKey(p.Cell) && !population.Near(p, 2).Any(a => WorldPopulation.Distance(a.At, p) < 2));
            var depth = F(row, "depth", 0);
            var floor = floors.MinBy(p => MathF.Abs(distances[p.Cell] - depth));
            if (floor is null) { why = "the dungeon has no free reachable floor"; return null; }
            return floor with { Heading = heading };
        }
        if (row.TryGetProperty("cell", out var cellText) && cellText.ValueKind == JsonValueKind.String)
        {
            var cell = WorldPopulation.Hex(cellText.GetString());
            var spot = new Placement(cell, F(row, "x", 0), F(row, "y", 0), F(row, "z", 0), heading);
            if (population.Surfaces.NearestGround(spot) is { } grounded) return grounded with { Heading = heading };
            if (OutdoorGrid.IsIndoor(cell))
            {
                var nearby = population.Surfaces.RoomFloors(cell >> 16, roofedOnly: true)
                    .Where(p => MathF.Abs(p.Z - spot.Z) < 5)
                    .MinBy(p => float.Hypot(p.X - spot.X, p.Y - spot.Y));
                if (nearby is not null && float.Hypot(nearby.X - spot.X, nearby.Y - spot.Y) <= 20)
                    return nearby with { Heading = heading };
            }
            why = "no verified ground near the specified cell";
            return null;
        }
        if (!row.TryGetProperty("north", out _) || !row.TryGetProperty("east", out _)) { why = "it needs north and east, a cell, or a dungeon"; return null; }
        if (GameServer.FromMapCoordinates(F(row, "north", 0), F(row, "east", 0)) is not { } near) { why = "its map coordinates are outside the world"; return null; }
        var height = population.Surfaces.TerrainHeight(near.Cell >> 16, near.X, near.Y);
        var guess = near with { Z = height ?? 0, Heading = heading };
        if (population.Surfaces.NearestGround(guess) is { } ground) return ground with { Heading = heading };
        if (height is { } h) return guess with { Z = h + 0.05f };
        why = "no ground is known there";
        return null;
    }
}
