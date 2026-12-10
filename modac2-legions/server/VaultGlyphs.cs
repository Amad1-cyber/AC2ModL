using System.Text.Json;
using System.Text.RegularExpressions;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Vault glyphs (content/glyphs.json, editable by the host). The 2002 data names a glyph for each vault in its key table
/// (enum 0x230000B4: Oriad, Naderu, ... Lostwish), the creatures that hoard them (creature profiles
/// <c>GP_&lt;creature&gt;&lt;place&gt;_GlyphDropperHoard</c>, enum 0x23000106: Banderling Ravers of Oriad, Gurog Captains of
/// Winterhollows, Tanglefoot Vermin ...) and places a portal inside each vault named after it ("Oriad Vault Dungeon"), and its
/// items read 720 = 1 for a key and 722 = 2 for a glyph, its doors and portals 721 for the lock; but it holds no glyph items
/// except a test one. Kingsland makes each glyph from a Runic Talisman (entity 0x470010D4: its model and icon, the vault's
/// glyph name), lets the hoarding creatures drop them, and opens its surface entrance for its glyph. Unavailable original
/// destinations use explicitly labelled Kingsland routes into inhabited dungeons.
/// </summary>
internal sealed class VaultGlyphs
{
    /// <summary>The 2002 item every glyph (and every quest item) is drawn as: since 0.4.40 the Runic Talisman, its model and icon.</summary>
    public const uint GlyphEntity = 0x470010D4; // the Runic Talisman: a real jewel the game draws in packs and loot
    private const uint GlyphQualities = 0x81000000 | (GlyphEntity & 0xFFFFFF), HoardProfiles = 0x23000106;
    /// <summary>
    /// The 2002 Test Glyph glyphs were made from until 0.4.40. Its developer class hung the game when a glyph lay in a corpse
    /// (the first glyph ever looted, 29 November 02:11); glyphs saved with it become Runic Talisman glyphs at login.
    /// </summary>
    public const uint LegacyGlyphEntity = 0x47001335;

    internal sealed class Vault(string key, string glyph, string portalName, uint entranceCell, string[] places)
    {
        public string Key { get; } = key;
        public string Glyph { get; } = glyph;
        public string PortalName { get; } = portalName;
        public string[] Places { get; } = places;
        public uint EntranceCell { get; } = entranceCell;
        public WorldActor? Entrance { get; set; }
        public bool AuthoredRoute { get; set; }
        /// <summary>The vault's landblock (where its own portal stands), 0 when the world does not place it.</summary>
        public uint Landblock { get; set; }
        public DungeonPortals.Dungeon? Dungeon { get; set; }
        /// <summary>The kinds of creature in the world that carry this glyph, with how many there are.</summary>
        public Dictionary<string, int> Hoarders { get; } = new();
    }

    public List<Vault> Vaults { get; } = new();
    public double DropChance { get; private set; } = 0.1;
    public SavedItem? Template { get; private set; }
    public int Profiles { get; private set; }

    public Vault? ByGlyph(string glyph) => Vaults.FirstOrDefault(v => v.Glyph.Equals(glyph, StringComparison.OrdinalIgnoreCase));

    /// <summary>The vaults whose key, glyph or name contains <paramref name="word"/>.</summary>
    public IEnumerable<Vault> Find(string word) => Vaults.Where(v =>
        v.Key.Contains(word, StringComparison.OrdinalIgnoreCase) || v.Glyph.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        v.PortalName.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>A glyph item for <paramref name="vault"/>.</summary>
    public SavedItem Make(Vault vault, ulong id) => new()
    {
        Id = id, Entity = GlyphEntity, Visual = Template!.Visual, Icon = Template.Icon, Mask = 0, Hand = 1, Name = vault.Glyph, Authored = true
    };

    /// <summary>A glyph: Kingsland's own item on the Runic Talisman (or the old Test Glyph), named "… Glyph", not a quest item.</summary>
    public static bool IsGlyph(SavedItem item) => (item.Entity == GlyphEntity || item.Entity == LegacyGlyphEntity) && item.Quest == 0 &&
        item.Name.EndsWith(" Glyph", StringComparison.Ordinal);

    internal static IEnumerable<uint> EntranceLandblocks(string contentPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(contentPath));
            return document.RootElement.GetProperty("vaults").EnumerateArray()
                .Select(row => row.TryGetProperty("entrance", out var e) ? e.GetString() : null)
                .Select(s => uint.TryParse(s?.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber,
                    null, out var cell) && DungeonCells.IsIndoor(cell) ? cell >> 16 : 0)
                .Where(b => b != 0).Distinct().ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        { return []; } // Load reports invalid/missing content once and leaves glyphs disabled.
    }

    /// <summary>"an Oriad Glyph", "a Kydi Glyph".</summary>
    public static string WithArticle(string noun) => (noun.Length > 0 && "AEIOU".Contains(char.ToUpperInvariant(noun[0])) ? "an " : "a ") + noun;

    internal static VaultGlyphs Load(WorldPopulation population, DatReader portal, string contentPath)
    {
        var glyphs = new VaultGlyphs();
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(contentPath));
            var root = document.RootElement;
            if (root.TryGetProperty("dropChance", out var chance) && chance.TryGetDouble(out var c) && c is >= 0 and <= 1) glyphs.DropChance = c;
            foreach (var row in root.GetProperty("vaults").EnumerateArray())
            {
                var key = row.GetProperty("key").GetString() ?? ""; var glyph = row.GetProperty("glyph").GetString() ?? "";
                var vault = row.GetProperty("vault").GetString() ?? "";
                var places = row.TryGetProperty("places", out var p) ? p.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : [key];
                if (key.Length == 0 || glyph.Length == 0 || vault.Length == 0) { Log.Warn("Glyphs: a vault in content/glyphs.json needs a key, a glyph and a vault; it is left out."); continue; }
                var entrance = row.TryGetProperty("entrance", out var e) ? e.GetString() : null;
                uint.TryParse(entrance?.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var entranceCell);
                glyphs.Vaults.Add(new Vault(key, glyph, vault, entranceCell, places));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn($"Glyphs: content/glyphs.json could not be read ({ex.Message}); there are no vault glyphs.");
            return glyphs;
        }

        // A finished Runic Talisman: its own icon and physics model, with a literal vault name.
        try
        {
            if (!portal.contains(new DataId(GlyphEntity)) || !portal.contains(new DataId(GlyphQualities))) throw new InvalidDataException("no Runic Talisman");
            using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(new DataId(GlyphQualities))));
            var quality = new CBaseQualities(reader);
            var physics = quality.dids?.TryGetValue((DataIdStat)1, out var phys) == true ? phys.id : 0;
            var physical = physics != 0 && portal.contains(new DataId(physics)) ? portal.readFileBytes(new DataId(physics)) : [];
            var visual = physical.Length >= 16 && BitConverter.ToUInt32(physical, 0) == 0x0B ? BitConverter.ToUInt32(physical, 12) : 0;
            var icon = quality.weenieDesc?.iconDid.id ?? 0;
            if (visual == 0 || !portal.contains(new DataId(visual)) || icon == 0 || !portal.contains(new DataId(icon))) throw new InvalidDataException("its model or icon is missing");
            glyphs.Template = new SavedItem { Entity = GlyphEntity, Visual = visual, Icon = icon, Mask = 0, Hand = 1, Name = "Glyph" };
        }
        catch (Exception ex)
        {
            Log.Warn($"Glyphs: the 2002 Runic Talisman (0x{GlyphEntity:X8}) cannot be used ({ex.Message}); vaults open without glyphs.");
            return glyphs;
        }

        // These are surface entrance buildings, not the underground vaults themselves.
        // Keep their recovered locations; where the capture has no usable portal, use a verified room floor.
        var model = population.Actors.Values.FirstOrDefault(a => a.IsPortal && a.Destination is not null);
        foreach (var vault in glyphs.Vaults)
        {
            var own = population.Actors.Values.FirstOrDefault(a => a.IsPortal && a.Name.Equals(vault.PortalName, StringComparison.OrdinalIgnoreCase));
            if (own is null && model is not null && population.Dungeons[vault.EntranceCell] is { } room &&
                population.Surfaces.NearestGround(new Placement(room.Cell, room.X, room.Y, room.Z, 0)) is { } floor)
            {
                own = new WorldActor { Id = 0x8140EB0000000000UL | vault.EntranceCell, Entity = model.Entity, Visual = model.Visual,
                    Type = model.Type, At = floor, SpawnAt = floor, Name = vault.PortalName };
                population.Add(own);
            }
            if (own is null) continue;
            own.NativeName = null; // the capture's vault name is literal, not the reused portal definition's generic name
            vault.Entrance = own;
            vault.Landblock = own.At.Cell >> 16;
        }

        // The hoarders: each profile's creature words, and the vault its place names (none: whichever vault is nearest).
        var profiles = new List<(string[] Words, Vault? Vault)>();
        try
        {
            using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(new DataId(HoardProfiles))));
            foreach (var name in new EnumMapper(reader).idToString.Values)
            {
                var match = Regex.Match(name, @"^GP_(\w+?)_GlyphDropperHoard$");
                if (!match.Success) continue;
                var body = match.Groups[1].Value;
                var (place, vault) = glyphs.Vaults.SelectMany(v => v.Places.Select(p => (Place: p, Vault: v)))
                    .Where(x => body.EndsWith(x.Place, StringComparison.Ordinal) && body.Length > x.Place.Length)
                    .OrderByDescending(x => x.Place.Length).FirstOrDefault();
                var creature = vault is null ? body : body[..^place.Length];
                var words = Regex.Matches(creature, "[A-Z][a-z]+").Select(m => m.Value).ToArray();
                if (words.Length > 0) profiles.Add((words, vault));
            }
        }
        catch (Exception ex) { Log.Warn($"Glyphs: the creature profiles (0x{HoardProfiles:X8}) cannot be read ({ex.Message}); no creature drops glyphs."); }
        glyphs.Profiles = profiles.Count;
        var placed = glyphs.Vaults.Where(v => v.Landblock != 0).ToList();
        static int Apart(uint a, uint b) { var dx = (int)(a >> 8) - (int)(b >> 8); var dy = (int)(a & 0xFF) - (int)(b & 0xFF); return dx * dx + dy * dy; }
        foreach (var actor in population.Actors.Values.Where(a => a.IsCreature && !a.Temporary))
        {
            var words = actor.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var matching = profiles.Where(p => p.Words.All(w => words.Contains(w, StringComparer.OrdinalIgnoreCase))).ToList();
            if (matching.Count == 0) continue;
            var candidates = matching.Any(p => p.Vault is null) ? placed : matching.Select(p => p.Vault!).Where(v => v.Landblock != 0).Distinct().ToList();
            if (candidates.Count == 0) continue;
            var block = actor.At.Cell >> 16;
            var chosen = candidates.MinBy(v => Apart(block, v.Landblock))!;
            actor.Glyph = chosen.Glyph;
            chosen.Hoarders[actor.Name] = chosen.Hoarders.GetValueOrDefault(actor.Name) + 1;
        }
        // Kingsland routes: an existing recovered destination wins. Otherwise use an inhabited dungeon whose creatures
        // are kin to the hoarders, then the closest typical level. Never seal an ordinary hall portal: several vaults may
        // share a destination, and a glyph is required only at its own surface entrance.
        foreach (var vault in placed)
        {
            var entrance = vault.Entrance!;
            // The route follows the recorded hoarders only: Kingsland's stand-ins (creatures restored as their kin, 0.4.59) carry and
            // drop the glyph too, but would move a newcomers' vault such as Arwic's to a harder dungeon.
            var hoarders = population.Actors.Values.Where(a => a.Glyph == vault.Glyph && !a.Generated).ToList();
            var level = hoarders.Count > 0 ? hoarders.OrderBy(a => a.Level).ElementAt(hoarders.Count / 2).Level : 1;
            var families = hoarders.SelectMany(a => a.Name.Split(' ')).Where(w => w.Length > 3).ToHashSet(StringComparer.OrdinalIgnoreCase);
            vault.Dungeon = entrance.Destination is { } recovered
                ? population.DungeonList.FirstOrDefault(d => d.Landblock == recovered.Cell >> 16)
                : population.DungeonList.OrderByDescending(d => population.Actors.Values.Any(a => a.IsCreature && a.At.Cell >> 16 == d.Landblock &&
                    a.Name.Split(' ').Any(families.Contains))).ThenBy(d => Math.Abs((long)d.TypicalLevel - level)).ThenBy(d => d.Landblock).FirstOrDefault();
            if (vault.Dungeon is not { } dungeon) continue;
            vault.AuthoredRoute = entrance.Destination is null;
            entrance.Destination ??= dungeon.Inside;
            entrance.RequiredLevel = dungeon.Entrances.FirstOrDefault().Portal?.RequiredLevel ?? 1;
            entrance.RequiredGlyph = vault.Glyph;
            entrance.Description = $"Opens for {WithArticle(vault.Glyph)}, which it keeps. Leads to {dungeon.Name}." +
                (vault.AuthoredRoute ? " This route is supplied by Kingsland; the original vault destination is unavailable." : "");
        }
        Log.Info($"Vault glyphs: {glyphs.Vaults.Count} vaults ({placed.Count} surface entrances placed, {glyphs.Vaults.Count(v => v.Dungeon is not null)} open " +
                 $"for their glyph); {glyphs.Profiles} creature profiles hoard them, {population.Actors.Values.Count(a => a.Glyph is not null)} creatures carry one " +
                 $"(dropped {glyphs.DropChance:P0} of the time); each glyph is drawn as the 2002 Runic Talisman (model 0x{glyphs.Template.Visual:X8}, icon 0x{glyphs.Template.Icon:X8}).");
        return glyphs;
    }
}
