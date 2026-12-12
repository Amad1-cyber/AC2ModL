// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AC2RE.Definitions;
using StringInfo = AC2RE.Definitions.StringInfo;

namespace MODAC2.Server;

/// <summary>
/// All installed NPC definitions and the reference NPC catalog. Missing client definitions use an installed NPC entity,
/// with their own name and a supported visual or an authored dressed body. No unavailable definition is sent to the game.
/// NPCs without a usable location gather at authored places near Arwic and the Lugian halls, as requested by the host.
/// Appearance and location reconstruction never grants a later NPC's quests, shop inventory or rewards.
/// </summary>
internal static class NpcPopulation
{
    internal sealed record Coverage(int Definitions, int Represented, int Gathered, int Conflicts)
    {
        /// <summary>Installed NPC definitions not placed because the game cannot run their class (see <see cref="NpcClasses"/>).</summary>
        public IReadOnlyList<(uint Entity, string Name, string Reason)> Withheld { get; init; } = [];

        /// <summary>
        /// Installed NPC-type objects the captures never placed (teaching stones, statues, shrines, totems, obelisks, ancestors,
        /// fonts…): left out, not crowded on a town's gathering grid where they do not belong (your 0.4.31 report on Arwic).
        /// The kingdoms' stones are kept: pledging needs them.
        /// </summary>
        public IReadOnlyList<(uint Entity, string Name)> Unplaced { get; init; } = [];
    }
    private sealed record Definition(uint Entity, uint Visual, string Name, string Role, string[] Topics, bool Native);
    // A Teaching Stone (TeachingStoneTraining): a finished, immobile 2002 NPC class. Until 0.4.20 this was "My First NPC", a
    // developers' test class on the moving NPC template, and the game crashed with it in view (see NpcClasses).
    internal const uint CompatibleEntity = 0x4700083B;
    private const ulong AuthoredIds = 0x8140ED0000000000UL;
    private static readonly (string Name, Placement At)[] Towns =
    [
        ("Arwic", new(0x75B90031, 131.13126f, 13.535009f, 126.6f, 0)),
        ("the Lugian halls", new(0x58740039, 147.74f, 15.13f, 161.75f, 0)),
    ];

    internal static string Plain(string name) => Regex.Replace(name, @"\s*\[[A-Za-z]{1,4}\]", "").Trim();

    /// <summary>Removed same-person placements (one person recorded by two packs), for the log.</summary>
    internal static int Twins { get; private set; }

    private static readonly string[] Plentiful = ["Stone", "Altar", "Obelisk", "Vendor", "Statue", "Shrine", "Totem", "Eater", "Virindi", "Ancestor", "Spirit", "Font", "Fount", "Cauldron"];

    /// <summary>A thing or trade the world has many of (Teaching Stone, Altar of Turmoil, Human Weapon Vendor), not one person.</summary>
    internal static bool ManyOf(string name) => Plain(name).Split(' ', ',', '-').Any(word => Plentiful.Contains(word, StringComparer.OrdinalIgnoreCase));
    private static bool SameName(string a, string b) => Plain(a).Equals(Plain(b), StringComparison.OrdinalIgnoreCase);
    private static uint Hex(JsonElement row, string key) => WorldPopulation.Hex(Text(row, key));
    private static string Text(JsonElement row, string key) => row.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";
    private static float Number(JsonElement row, string key, float fallback = 0) =>
        float.TryParse(Text(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;

    internal static Coverage Add(Dictionary<ulong, WorldActor> actors, JsonElement content, DatReader portal, DatReader cells,
        Func<JsonElement, WorldActor?> nativePlacement, Func<StringInfo?, string> resolve)
    {
        var definitions = new SortedDictionary<uint, Definition>();
        foreach (var id in portal.dids.Where(id => id.id >> 24 == 0x81).OrderBy(id => id.id))
        {
            var entity = 0x47000000 | (id.id & 0xFFFFFF);
            if (!portal.contains(new DataId(entity))) continue;
            CBaseQualities q;
            try { using var r = portal.getFileReader(id); q = new CBaseQualities(r); }
            catch (Exception) { continue; } // Unsupported quality formats are not treated as NPCs.
            var type = q.ints?.GetValueOrDefault((IntStat)0x14) ?? 0;
            if ((type & 0xFFFF) != 0x4F || (type & 0xFFFF0000) == 0x10000) continue;
            var name = resolve(q.weenieDesc?.name);
            if (string.IsNullOrWhiteSpace(name)) name = "Unnamed NPC";
            definitions[entity] = new(entity, WorldPopulation.OwnVisual(portal, q), name, "native", [], true);
        }
        // Only definitions whose class the game can run as an NPC; the others are withheld, also where the captures placed them.
        var classes = NpcClasses.Load(portal);
        var withheld = new List<(uint Entity, string Name, string Reason)>();
        foreach (var entity in definitions.Keys.ToList())
            if (classes.Verdict(portal, entity) is { } reason)
            {
                withheld.Add((entity, definitions[entity].Name, reason));
                definitions.Remove(entity);
            }
        // By why (9 December 2026): which classes make installed NPC definitions unusable.
        Log.Info("NPC definitions withheld, by reason: " + string.Join("; ", withheld.GroupBy(w => w.Reason.Length > 70 ? w.Reason[..70] : w.Reason).OrderByDescending(g => g.Count())
            .Select(g => $"{g.Count()} x {g.Key} (e.g. {string.Join(", ", g.Take(4).Select(w => w.Name))})")));
        var unsafeEntities = withheld.Select(w => w.Entity).ToHashSet();
        foreach (var id in actors.Where(a => a.Value.IsNpc && unsafeEntities.Contains(a.Value.Entity)).Select(a => a.Key).ToList()) actors.Remove(id);
        if (!portal.contains(new DataId(CompatibleEntity)) || classes.Verdict(portal, CompatibleEntity) is { } compatibleProblem)
            throw new InvalidDataException($"NPC reconstruction needs the installed 2002 NPC entity 0x{CompatibleEntity:X8} with a finished immobile class.");
        if (content.TryGetProperty("npcCatalog", out var catalog))
            foreach (var row in catalog.EnumerateArray())
            {
                var entity = row.GetProperty("entity").GetUInt32();
                var name = Plain(Text(row, "name"));
                if (name.Length == 0) continue;
                if (definitions.TryGetValue(entity, out var native))
                {
                    if (!SameName(native.Name, name))
                        throw new InvalidDataException($"NPC catalog identity 0x{entity:X8} conflicts with installed {native.Name}.");
                    continue; // Installed definitions keep their own identity, appearance and dialogue.
                }
                var topics = row.TryGetProperty("topics", out var t) ? t.EnumerateArray().Select(v => v.GetString() ?? "").Where(v => v.Length > 0).ToArray() : [];
                definitions[entity] = new(entity, row.GetProperty("visual").GetUInt32(), name, Text(row, "role"), topics, false);
            }
        foreach (var actor in actors.Values.Where(a => a.IsNpc))
        {
            actor.NpcSourceEntity = actor.Entity;
            actor.NpcOrigin = "recorded";
            actor.NpcRole = "native";
        }

        // Sort precedence: curated/reference placements before raw capture snapshots. Do not give an unrelated creature
        // an NPC name just because a later build reused its entity number; unnamed rows must also match the NPC visual.
        var candidates = content.TryGetProperty("npcPlacements", out var placements) ? placements.EnumerateArray().ToArray() : [];
        var conflicts = 0;
        foreach (var row in candidates.OrderBy(row => Text(row, "pack").StartsWith("capture", StringComparison.Ordinal) ? 1 : 0))
        {
            var entity = Hex(row, "entity");
            if (!definitions.TryGetValue(entity, out var definition)) continue;
            var given = Text(row, "name");
            var named = given.Length > 0 && given != "-" && !given.StartsWith('%');
            if (named ? !SameName(given, definition.Name) : !definition.Native && Hex(row, "visual") != definition.Visual)
            { conflicts++; continue; }
            var iid = Convert.ToUInt64(Text(row, "iid").Replace("0x", "", StringComparison.OrdinalIgnoreCase), 16);
            if (actors.ContainsKey(iid)) continue;
            var at = new Placement(Hex(row, "cell"), Number(row, "x", float.NaN), Number(row, "y", float.NaN), Number(row, "z", float.NaN), 0);
            if (!Usable(cells, at)) continue;
            var actor = definition.Native ? nativePlacement(row) : Rebuild(definition, portal, at);
            if (actor is null || !actor.IsNpc) continue;
            actor.Id = iid;
            actor.NpcSourceEntity = entity;
            actor.NpcOrigin = "recorded (" + Text(row, "pack") + ")";
            actor.NpcRole = definition.Role;
            actor.Orientation = [Number(row, "qw", 1), Number(row, "qx"), Number(row, "qy"), Number(row, "qz")];
            if (!definition.Native) actor.Scale = Math.Clamp(Number(row, "scale", 1), 0.1f, 3);
            actors.Add(iid, actor);
        }

        // The same person recorded by two packs stands once (0.4.39, your "there's more than 1 Orven and Adaro": Adaro, Orven,
        // Karin Dirae and others were each placed by the curated and the recovered pack). The first, curated placement stays;
        // the identity is the same, so their quests stay theirs. Things and trades the world has many of (stones, altars,
        // obelisks, vendors…) keep every placement.
        foreach (var group in actors.Values.Where(a => a.IsNpc && !ManyOf(a.Name))
                     .GroupBy(a => (a.NpcSourceEntity, Plain(a.Name).ToLowerInvariant())).Where(g => g.Count() > 1).ToList())
            foreach (var twin in group.Skip(1).ToList()) { actors.Remove(twin.Id); Twins++; }

        var gathered = 0;
        var ground = new TerrainGround(portal, cells);
        var represented = actors.Values.Where(a => a.IsNpc).Select(a => a.NpcSourceEntity).ToHashSet();
        var townSlots = new int[Towns.Length];
        var unplaced = new List<(uint Entity, string Name)>();
        foreach (var definition in definitions.Values.Where(d => !represented.Contains(d.Entity)))
        {
            // The game's own NPC-type objects with no recorded place do not belong beside a town; only the kingdoms' stones
            // go there, because pledging to a kingdom needs one.
            if (definition.Native && !definition.Name.Equals("Kingdom Stone", StringComparison.OrdinalIgnoreCase))
            {
                unplaced.Add((definition.Entity, definition.Name));
                continue;
            }
            var townIndex = definition.Name.Contains("Lugian", StringComparison.OrdinalIgnoreCase) ? 1 :
                definition.Name.Contains("Human", StringComparison.OrdinalIgnoreCase) ? 0 : gathered % Towns.Length;
            var town = Towns[townIndex];
            Placement? at = null;
            // A grid beside the arrival point, with a free central aisle and three metres between people.
            // Heights come from the 2002 landscape's actual triangles; cave openings and cliffs are skipped.
            while (townSlots[townIndex] < 240)
            {
                var slot = townSlots[townIndex]++;
                // Away from the arrival point and loosely spread (0.4.39, your "remove the army from the start area of Arwic"): a
                // sunflower around a point 55 m west, about 5.5 m between people (the nearest some 24 m from the arrival point),
                // instead of rows beside the newcomers.
                var radius = 5.5f * MathF.Sqrt(slot + 0.5f); var angle = slot * 2.39996f;
                var spot = OutdoorGrid.Offset(town.At.Cell, town.At.X, town.At.Y, -55 + MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
                if (ground.At(spot.Cell, spot.X, spot.Y) is not { } z) continue;
                var candidate = new Placement(spot.Cell, spot.X, spot.Y, z + 0.05f, 0);
                if (!Usable(cells, candidate) || actors.Values.Any(a => WorldPopulation.Distance(candidate, a.At) < 2.5f)) continue;
                at = candidate; break;
            }
            if (at is null) throw new InvalidDataException($"No free gathering place for {definition.Name} near {town.Name}.");
            var actor = definition.Native ? GatherNative(definition, portal, at, resolve) : Rebuild(definition, portal, at);
            actor.Id = AuthoredIds | definition.Entity;
            actor.NpcSourceEntity = definition.Entity;
            actor.NpcOrigin = "authored gathering near " + town.Name;
            actor.NpcRole = definition.Role;
            if (!actors.TryAdd(actor.Id, actor)) throw new InvalidDataException("Authored NPC identity collision.");
            represented.Add(definition.Entity);
            gathered++;
        }
        var count = definitions.Keys.Count(represented.Contains);
        if (count + unplaced.Count != definitions.Count) throw new InvalidDataException("The NPC catalog is not fully accounted for.");
        return new(definitions.Count, count, gathered, conflicts) { Withheld = withheld, Unplaced = unplaced };
    }

    private static bool Usable(DatReader cells, Placement at)
    {
        if ((!OutdoorGrid.IsOutdoor(at.Cell) && !OutdoorGrid.IsIndoor(at.Cell)) || !float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z)) return false;
        if (OutdoorGrid.IsOutdoor(at.Cell) && (at.X is < 0 or >= 160 || at.Y is < 0 or >= 160)) return false;
        return cells.contains(new DataId(OutdoorGrid.IsOutdoor(at.Cell) ? (at.Cell & 0xFFFF0000) | 0xFFFF : at.Cell));
    }

    /// <summary>
    /// One installed NPC-type object (a cauldron, an obelisk, a stone, a person) stood where the captures never placed it (QuestPlaces.cs, your
    /// "restore all quests ... add back all NPC's and OBJECTIVE points"): its own entity, model, name and words, and only when the game can
    /// run its class. Null, with the reason, when the installed data cannot give one.
    /// </summary>
    internal static WorldActor? NativeObject(DatReader portal, uint entity, Placement at, Func<StringInfo?, string> resolve, out string problem)
    {
        problem = "";
        var qualityId = new DataId(0x81000000 | (entity & 0xFFFFFF));
        if (!portal.contains(new DataId(entity)) || !portal.contains(qualityId)) { problem = "the installed data has no such object"; return null; }
        CBaseQualities q;
        try { using var r = portal.getFileReader(qualityId); q = new CBaseQualities(r); }
        catch (Exception) { problem = "its definition cannot be read"; return null; }
        var type = q.ints?.GetValueOrDefault((IntStat)0x14) ?? 0;
        if ((type & 0xFFFF) != 0x4F || (type & 0xFFFF0000) == 0x10000) { problem = "it is not a person or thing the game draws as an NPC"; return null; }
        if (NpcClasses.Load(portal).Verdict(portal, entity) is { } reason) { problem = reason; return null; }
        var visual = WorldPopulation.OwnVisual(portal, q);
        if (visual == 0) { problem = "it has no model"; return null; }
        var name = resolve(q.weenieDesc?.name);
        return GatherNative(new Definition(entity, visual, string.IsNullOrWhiteSpace(name) ? "Unnamed NPC" : name, "native", [], true), portal, at, resolve);
    }

    private static WorldActor GatherNative(Definition definition, DatReader portal, Placement at, Func<StringInfo?, string> resolve)
    {
        if (definition.Visual == 0) return Rebuild(definition, portal, at);
        using var reader = portal.getFileReader(new DataId(0x81000000 | (definition.Entity & 0xFFFFFF)));
        var q = new CBaseQualities(reader);
        var nativeName = q.weenieDesc?.name;
        var description = q.stringInfos?.TryGetValue((StringInfoStat)258, out var text) == true ? resolve(text) : "";
        return new WorldActor { Entity = definition.Entity, Visual = definition.Visual, Type = 0x2004F, Name = definition.Name,
            NativeName = resolve(nativeName).Length > 0 ? nativeName : null, At = at, SpawnAt = at,
            Description = description.StartsWith("DUMMY TEXT", StringComparison.OrdinalIgnoreCase) ? "" : description };
    }

    private static WorldActor Rebuild(Definition definition, DatReader portal, Placement at)
    {
        var visual = definition.Visual;
        byte[]? body = null;
        if (visual >> 24 != 0x1F || !portal.contains(new DataId(visual)))
        {
            // Species/sex not recovered are an explicitly authored appearance, editable here; no later assets are needed.
            var species = definition.Name.Contains("Lugian", StringComparison.OrdinalIgnoreCase) ? SpeciesType.Lugian :
                definition.Name.Contains("Tumerok", StringComparison.OrdinalIgnoreCase) ? SpeciesType.Tumerok : SpeciesType.Human;
            var sex = (definition.Entity & 1) == 0 ? SexType.Male : SexType.Female;
            var character = new SavedCharacter { Species = species, Sex = sex };
            visual = Appearance.Find(species, sex)!.Visual;
            body = Appearance.VisualDesc(character);
        }
        return new WorldActor { Entity = CompatibleEntity, Visual = visual, NpcVisual = body, Type = 0x2004F,
            Name = definition.Name, At = at, SpawnAt = at, RebuiltNpc = true, Topics = definition.Topics.ToList(),
            Description = definition.Role == "vendor" ? "Trader. Trading services are not available yet." :
                definition.Topics.Length == 0 ? "A resident of Kingsland. There is no task available here yet." : "" };
    }
}
