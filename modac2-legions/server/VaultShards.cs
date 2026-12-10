// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The vaults' story shards (0.4.60, your "Arwic glyph does not have a crystal at the end of it, that tells the story, it is not
/// appearing"). The glyph says it: "At the end of each Vault, you will gain a great reward of experience, and witness a secret
/// from Dereth's past." At the far end of each vault's own interior (the Arwic Vault Dungeon, where its Elder warden stands;
/// a vault whose interior this data lacks: where its glyph's door leads), the room one walks furthest to and clear of the
/// creatures' own places, the crystal its retail quest names ("Use the Arwic Shard."), drawn with the 2002 data's own shard
/// (content/shards.json: its names and stories are the game's own words). Reaching it or using it shows its vision
/// (VaultShardGameplay.cs).
/// </summary>
internal sealed class VaultShards
{
    internal sealed record Shard(VaultGlyphs.Vault Vault, string Name, string Title, string Story, WorldActor Actor, string Where, Placement Inside, bool Retail)
    {
        /// <summary>Its vision: the game's own Story scene it grants and plays (VaultShardGameplay), and the lines told in it.</summary>
        public Vision Film { get; init; } = new(0, []);
    }

    /// <summary>
    /// A vision: the game's Story scene (a SceneId, 0 for none), its subtitles by the scene's own text keys (the strings the 2002
    /// English data left empty), and its lines in order (told as the text when the scene is not in the data).
    /// </summary>
    internal sealed record Vision(uint Scene, string[] Lines)
    {
        public Dictionary<uint, string> Subtitles { get; init; } = new();
    }

    /// <summary>The act a Story scene belongs to (AC2RE's ActId: Osteth, Linvak, Omishan, Prologue) and its number in the act.</summary>
    public static (uint Act, uint Number) ActOf(uint scene) => scene switch
    {
        >= 0x40000009 and <= 0x40000010 => (0x40000005, scene - 0x40000008),
        >= 0x40000011 and <= 0x40000018 => (0x40000006, scene - 0x40000010),
        >= 0x40000019 and <= 0x40000020 => (0x40000007, scene - 0x40000018),
        0x40000021 => (0x40000008, 1),
        _ => (0, 0),
    };

    /// <summary>The shards' instance ids (no other generated object uses 0x8140F9).</summary>
    public const ulong Ids = 0x8140F90000000000UL;

    /// <summary>The 2002 data's shard objects are of this kind (the Cragstone Shard's and the captured Menhir Shard's type).</summary>
    public const uint ShardType = 0x300081;

    public List<Shard> All { get; } = new();
    /// <summary>How near (metres) a player must come for the shard to wake by itself.</summary>
    public float TouchMetres { get; private set; } = 3.5f;
    /// <summary>The first vision's experience: this many levels' worth at the vault's level.</summary>
    public uint RewardLevels { get; private set; } = 2;
    /// <summary>The Shard's protection while its vision is told (the game's own Shard Protection): no fight starts.</summary>
    public float ProtectSeconds { get; private set; } = 20;

    public Shard? Of(ulong actor) => All.FirstOrDefault(s => s.Actor.Id == actor);
    public Shard? ForGlyph(string glyph) => All.FirstOrDefault(s => s.Vault.Glyph.Equals(glyph, StringComparison.OrdinalIgnoreCase));

    /// <summary>Once, when the world loads, after the vaults' routes and the quiet interiors' creatures are known.</summary>
    internal static VaultShards Place(WorldPopulation population, string contentPath)
    {
        var shards = new VaultShards();
        var rows = new List<(string Key, string Name, string Title, string Story, Vision Vision)>();
        uint entity = 0;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(contentPath));
            var root = document.RootElement;
            uint.TryParse(root.GetProperty("entity").GetString()?.Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                System.Globalization.NumberStyles.HexNumber, null, out entity);
            if (root.TryGetProperty("touchMetres", out var touch) && touch.TryGetSingle(out var metres) && metres is > 0.5f and <= 20) shards.TouchMetres = metres;
            if (root.TryGetProperty("rewardLevels", out var levels) && levels.TryGetUInt32(out var count) && count <= 10) shards.RewardLevels = count;
            if (root.TryGetProperty("protectSeconds", out var protect) && protect.TryGetSingle(out var seconds) && seconds is >= 0 and <= 300) shards.ProtectSeconds = seconds;
            foreach (var row in root.GetProperty("shards").EnumerateArray())
            {
                string Text(string name) => row.TryGetProperty(name, out var value) ? value.GetString()?.Trim() ?? "" : "";
                if (Text("key").Length == 0 || Text("name").Length == 0 || Text("story").Length == 0)
                { Log.Warn("Shards: a shard in content/shards.json needs a key, a name and a story; it is left out."); continue; }
                // Its vision: its Story scene, and the lines of its "vision" (else its story alone).
                uint.TryParse(Text("scene").Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var sceneId);
                if (ActOf(sceneId).Act == 0) sceneId = 0;
                var vision = new Vision(sceneId, [Text("story")]);
                if (row.TryGetProperty("vision", out var v) && v.ValueKind == JsonValueKind.Object &&
                    v.TryGetProperty("subtitles", out var said) && said.ValueKind == JsonValueKind.Object)
                {
                    var subtitles = new Dictionary<uint, string>();
                    foreach (var line in said.EnumerateObject())
                        if (uint.TryParse(line.Name.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var key) &&
                            line.Value.GetString() is { Length: > 0 } words)
                            subtitles[key] = words;
                    if (subtitles.Count > 0) vision = new Vision(sceneId, subtitles.Values.ToArray()) { Subtitles = subtitles };
                }
                rows.Add((Text("key"), Text("name"), Text("title"), Text("story"), vision));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn($"Shards: content/shards.json could not be read ({ex.Message}); the vaults have no shards.");
            return shards;
        }
        var model = population.ShardDefinitions.FirstOrDefault(d => d.Entity == entity);
        if (model.Visual == 0) { Log.Warn($"Shards: the 2002 shard 0x{entity:X8} is not in this data; the vaults have no shards."); return shards; }

        var spots = new List<Placement>();
        var missing = new List<string>();
        var walked = new Dictionary<string, float>();
        foreach (var row in rows)
        {
            var vault = population.Glyphs.Vaults.FirstOrDefault(v => v.Key.Equals(row.Key, StringComparison.OrdinalIgnoreCase));
            if (vault?.Entrance is not { } door) { missing.Add(row.Key); continue; }
            WorldActor Make(Placement at) => new()
            {
                Id = Ids | (uint)shards.All.Count, Entity = entity, Visual = model.Visual, Type = ShardType, At = at, SpawnAt = at,
                Name = row.Name, Description = (row.Title.Length > 0 ? row.Title + ": " : "") + row.Story,
            };
            // Where the retail game had it (your screenshot: the Arwic Vault's inner chamber, 0x00BD, the beam of light between its
            // two flames), when a portal leads into that chamber (the Arwic one's from the Drudge Keeper's room, 0x00EC).
            if (population.CapturedShards.FirstOrDefault(c => c.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase)) is { } retail &&
                population.Actors.Values.Where(a => a.IsPortal && a.Destination is { } d && d.Cell >> 16 == retail.At.Cell >> 16 && a.At.Cell >> 16 != retail.At.Cell >> 16)
                    .OrderBy(a => a.Id).FirstOrDefault() is { Destination: { } arrival })
            {
                // On the chamber's floor under the captured spot (every object stands on a verified floor: NpcTests).
                var at = population.Surfaces.PlaceCaptured(retail.At, out _) ?? retail.At;
                var placed = Make(at);
                population.Add(placed); spots.Add(at); walked[row.Key] = WorldPopulation.Distance(arrival, at);
                shards.All.Add(new Shard(vault, row.Name, row.Title, row.Story, placed, "in the vault's inner chamber, beyond its warden", arrival, true) { Film = row.Vision });
                continue;
            }
            // The vault's own interior: where a portal standing in its entrance room leads (the Arwic Vault's, beside the glyph's
            // door, into 0x00DE, the Arwic Vault Dungeon whose warden is its Elder); else where the glyph's door leads.
            var gate = population.Actors.Values.Where(a => a.IsPortal && a != door && a.At.Cell == vault.EntranceCell &&
                a.Destination is { } d && OutdoorGrid.IsIndoor(d.Cell)).OrderBy(a => a.Id).FirstOrDefault();
            var inside = gate?.Destination ?? door.Destination;
            if (inside is null || !OutdoorGrid.IsIndoor(inside.Cell)) { missing.Add(row.Key); continue; }
            var place = gate is not null ? vault.PortalName : vault.Dungeon?.Name ?? vault.PortalName;
            var block = inside.Cell >> 16;
            var rooms = population.Surfaces.RoomFloors(block).Where(r => population.Dungeons[r.Cell] is not null).ToList();
            // The far end is the furthest one can walk from where one arrives, through the doorways (a room with no way through,
            // or another dungeon sharing the landblock, is not the end of this one).
            var walk = population.Dungeons.WalkingDistances(inside.Cell);
            if (walk.Count > 1) rooms = rooms.Where(r => walk.ContainsKey(r.Cell)).ToList();
            if (rooms.Count == 0) { missing.Add(row.Key); continue; }
            float Far(Placement room) => walk.TryGetValue(room.Cell, out var metres) ? metres : WorldPopulation.Distance(inside, room);
            var places = population.Actors.Values.Where(a => a.IsCreature && a.At.Cell >> 16 == block).Select(a => a.At).ToList();
            var furthest = rooms.Max(Far);
            // The furthest room clear of the creatures' own places (the vault's warden stands nearest it) and of the other vaults'
            // shards (several vaults whose own interiors this data lacks lead into one dungeon).
            var end = rooms.Where(r => places.All(p => WorldPopulation.Distance(p, r) >= 3) && spots.All(o => WorldPopulation.Distance(o, r) >= 4)).MaxBy(Far);
            if (end is null || Far(end) < furthest / 2)
            {
                // Its far end already holds another vault's shard: this one stands beside it, on that room's floor.
                var far = rooms.MaxBy(Far)!;
                end = far;
                foreach (var (dx, dy) in new[] { (1.6f, 0f), (-1.6f, 0f), (0f, 1.6f), (0f, -1.6f), (1.6f, 1.6f), (-1.6f, -1.6f), (1.6f, -1.6f), (-1.6f, 1.6f), (3f, 0f), (-3f, 0f), (0f, 3f), (0f, -3f) })
                    if (population.Surfaces.NearestGround(far with { X = far.X + dx, Y = far.Y + dy }) is { } beside && beside.Cell == far.Cell &&
                        spots.All(o => WorldPopulation.Distance(o, beside) >= 1.2f))
                    { end = beside; break; }
            }
            spots.Add(end); walked[row.Key] = Far(end);
            var actor = Make(end);
            population.Add(actor);
            shards.All.Add(new Shard(vault, row.Name, row.Title, row.Story, actor, $"at the far end of {(place.StartsWith("the ", StringComparison.Ordinal) ? place : "the " + place)}", inside, false) { Film = row.Vision });
        }
        var arwic = shards.All.FirstOrDefault(s => s.Vault.Key == "Arwic");
        Log.Info($"Shards: {shards.All.Count} vaults keep their story shard, {shards.All.Count(s => s.Retail)} where the retail game had it in the vault's inner " +
                 $"chamber, the others at the far end of the vault's interior or of where its glyph's door leads (the 2002 shard 0x{entity:X8}, model " +
                 $"0x{model.Visual:X8}){(arwic is null ? "" : $"; the {arwic.Name} in room 0x{arwic.Actor.At.Cell:X8} ({arwic.Actor.At.X:0.0}, {arwic.Actor.At.Y:0.0}, " +
                 $"{arwic.Actor.At.Z:0.0}), {arwic.Where}, {walked[arwic.Vault.Key]:0} m from where one arrives")}" +
                 $"{(missing.Count > 0 ? $"; none for {string.Join(", ", missing)} (no rooms to stand in)" : "")}.");
        return shards;
    }
}
