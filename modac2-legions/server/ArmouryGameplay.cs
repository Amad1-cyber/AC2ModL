// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's armoury (0.4.77 "Armor-Ethics", shared/ArmouryCatalog.cs): the squire swords and knight shields of five metals, the
/// elemental squire swords, the hauberks and headgear of every material and the fifty named sets, each a definition of a native
/// 2002 item under its own name, words and armour. They come from creatures' corpses, from every treasure chest, from the
/// adventurers' caches beside the wilderness camps and in the dungeons, and from crafting (@recipes NAME).
/// <list type="bullet">
/// <item>Bodies: the set pieces and the clothing are made for the human man and woman (the 2002 data's human worn looks, one for
/// each); the swords, shields and the plain headgear for everyone.</item>
/// <item>Colour: each worn piece's palette keys (0x2 primary, 0xE secondary, 0x41000004 trim) are set to the native palette entry
/// nearest the catalog's colour; swords and shields take the weapon palette (0x200001C4); the elemental swords their glow
/// (0x200001A6). The native palettes are what the 2002 game can draw, so the colours are near the reference sheets, not exact.</item>
/// <item>Headgear is drawn by the Remastery copies' own records (tools/Remaster/Headgear.cs), fitted to each body's head; a game
/// without them is sent the body without it (CrownlessGameplay.cs). Shoulderwear counts for armour; the 2002 bodies have no
/// shoulder mesh, so it is not drawn.</item>
/// </list>
/// </summary>
internal sealed partial class GameServer
{
    private const ulong FirstCacheId = 0x8140000000F20001;
    /// <summary>The armoury's recipe ids: well above the installed recipes' (which are below 10,000).</summary>
    internal const uint FirstArmouryRecipe = 60000;
    private const float CacheDistance = 11;
    /// <summary>The adventurers' caches (chests in <see cref="_chests"/> that hold the armoury's pieces rather than treasure).</summary>
    private readonly HashSet<ulong> _caches = new();

    /// <summary>The palette picks per (catalog index, worn look): key to intensity.</summary>
    private static readonly Dictionary<(int Index, uint Look), Dictionary<uint, float>> WornTints = new();
    /// <summary>The weapon palette's (0x200001C4 key 0x2) pick per catalog index.</summary>
    private static readonly Dictionary<int, float> HeldTints = new();

    private const uint WeaponPalette = 0x200001C4, ItemEffectTable = 0x200001A6, ItemEffectKey = 0x81000001;

    /// <summary>The catalog entry an item is: an authored item of the entry's base under one of its names ("Fine Iron Coif").</summary>
    internal static ArmouryItem? ArmouryOf(SavedItem? item) =>
        item is { Authored: true } && ArmouryCatalog.Find(item.Name) is { } entry && entry.Base == item.Entity ? entry : null;

    /// <summary>A new item made from a template, with everything an authored item carries (corpse loot, crafting, a pack split).</summary>
    internal static SavedItem CopyOf(SavedItem template, ulong id, string? name = null)
    {
        var item = new SavedItem
        {
            Id = id, Entity = template.Entity, Visual = template.Visual, Implement = template.Implement, Mask = template.Mask,
            Hand = template.Hand, Name = name ?? template.Name, Authored = template.Authored, Text = template.Text,
            ArmourOverride = template.ArmourOverride, ExperienceBonus = template.ExperienceBonus,
            DamageLow = template.DamageLow, DamageHigh = template.DamageHigh,
        };
        item.TakeDefinitionFrom(template);
        item.CopyCraftStateFrom(template);
        return item;
    }

    /// <summary>The hauberk materials drawn with the vest's icon rather than the breastplate's (their pieces are cloth, not plate).</summary>
    private static readonly HashSet<string> SoftMaterials = new(StringComparer.OrdinalIgnoreCase) { "Cloth", "Cotton", "Silk", "Leather" };

    private void ActivateArmoury()
    {
        if (_world is null) return;
        var templates = _world.Population.ItemTemplates;
        // The pack icons (0.4.92): the 2002 data draws one question mark for all armour, so each piece is lent the picture of a game
        // item that looks like it - helm, pauldron, breastplate, vest, leggings, boots, gauntlet, kite shield, sword (ItemIcons below).
        var pieceIcons = new Dictionary<ArmouryPiece, uint>
        {
            [ArmouryPiece.Head] = KnownIcon("0x41005347"), [ArmouryPiece.Shoulders] = KnownIcon("0x41005348"), [ArmouryPiece.Torso] = KnownIcon("0x41000694"),
            [ArmouryPiece.Legs] = KnownIcon("0x41000682"), [ArmouryPiece.Feet] = KnownIcon("0x410048D0"), [ArmouryPiece.Hands] = KnownIcon("0x410005C1"),
            [ArmouryPiece.Shield] = KnownIcon("0x410009C6"), [ArmouryPiece.Sword] = KnownIcon("0x41004430"),
        };
        var softTorso = KnownIcon("0x41001A98"); // the vest: tanned and woven hauberks
        var made = 0; var iconed = 0; var lookless = new List<string>(); var missing = new List<string>();
        foreach (var entry in ArmouryCatalog.All)
        {
            if (!templates.TryGetValue(entry.Base, out var source)) { missing.Add($"{entry.Name} (0x{entry.Base:X8})"); continue; }
            var held = entry.Piece is ArmouryPiece.Sword or ArmouryPiece.Shield;
            // Authored before its definition is taken, so its own name stays (never the base's native one).
            var template = new SavedItem
            {
                Entity = source.Entity, Visual = source.Visual, Implement = source.Implement, Mask = held ? source.Mask : entry.Mask,
                Hand = source.Hand, Name = entry.Name, Authored = true,
            };
            template.TakeDefinitionFrom(source);
            template.Text = entry.Text;
            template.ArmourOverride = entry.Armour;
            // Its worn looks for the bodies it is made for only (a set piece fits the human man and woman).
            if (source.Worn is { Count: > 0 } worn)
            {
                template.Worn = worn.Where(p => entry.Bodies.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
                if (template.Worn.Count == 0) lookless.Add(entry.Name);
            }
            else if (!held && entry.Piece is not (ArmouryPiece.Head or ArmouryPiece.Shoulders)) lookless.Add(entry.Name);
            var icon = entry.Piece == ArmouryPiece.Torso && SoftMaterials.Contains(entry.Material) && softTorso != 0 ? softTorso : pieceIcons.GetValueOrDefault(entry.Piece);
            if (icon != 0) { template.Icon = icon; iconed++; }
            templates[entry.Template] = template;
            made++;
        }
        foreach (var name in missing) Log.Warn($"Armoury: {name} has no base definition in this game's data; left out.");
        foreach (var name in lookless) Log.Warn($"Armoury: {name} has no human worn look in this game's data.");
        var tinted = TintArmoury();
        Script2002.ItemLook = HeldLook;
        var recipes = AddArmouryRecipes();
        Log.Info($"Armoury (Armor-Ethics): {made} of {ArmouryCatalog.All.Count} pieces ({ArmouryCatalog.SetNames.Count} sets, {ArmouryCatalog.Headgear.Count} headpieces " +
                 $"in {ArmouryCatalog.HeadSlots} fitted looks); {tinted}; {iconed} with the pack icon of their slot; {recipes} recipes (@recipes NAME). Found on corpses, in every chest and in the adventurers' caches.");
    }

    /// <summary>
    /// The grades of the armoury's body armour (1 December 2026, your "armors ... for enable craftmanship are higher armor grades, and
    /// discovering from enemy corpses/chests that are lower armor grades"): a piece found on a corpse, in a chest or in a cache has only
    /// <see cref="FoundPercent"/> of the armour of the same piece forged at a forge, and a crafted one has the full armour and
    /// <see cref="CraftedQuality"/> points of quality besides (a mutation can add one more). So a found named set is the lowest grade,
    /// a crafted copper piece beats it, and a crafted gold piece is the highest. Swords and shields keep their metals' own bonuses.
    /// </summary>
    internal const int FoundPercent = 75, CraftedQuality = 2;

    /// <summary>A found piece's armour: its percentage of the forged piece's, at least 1 (0: not body armour, which keeps its own).</summary>
    internal static int FoundArmour(ArmouryItem entry) =>
        entry.Piece is ArmouryPiece.Sword or ArmouryPiece.Shield || entry.Armour <= 0 ? 0 : Math.Max(1, (entry.Armour * FoundPercent + 50) / 100);

    /// <summary>The piece of the armoury for someone of <paramref name="level"/> who is <paramref name="who"/> (a piece made for their
    /// body), from the pieces at most three levels above and, where there are any, at most twelve below; null when none suits.</summary>
    private SavedItem? RollArmoury(uint level, SavedCharacter? who)
    {
        if (_world is null) return null;
        var templates = _world.Population.ItemTemplates;
        var key = who is null ? 0 : Apparel.Key(who.Species, who.Sex);
        var fits = ArmouryCatalog.All.Where(e => e.Level <= level + 3 && (key == 0 || e.Bodies.Contains(key)) && templates.ContainsKey(e.Template)).ToList();
        if (fits.Count == 0) return null;
        var near = fits.Where(e => e.Level + 12 >= level).ToList();
        var pool = near.Count > 0 ? near : fits;
        return templates[pool[Random.Shared.Next(pool.Count)].Template];
    }

    /// <summary>A kill's armoury piece: 15% plus half a percent a level (at most 35%), always from a warden, an event's creature or
    /// with @treasure always.</summary>
    private SavedItem? RollArmouryDrop(WorldActor actor, SavedCharacter owner)
    {
        var chance = _treasureAlways || actor.WardenOf is not null || actor.Temporary ? 1.0 : Math.Min(0.35, 0.15 + actor.Level / 200.0);
        if (Random.Shared.NextDouble() >= chance || RollArmoury(Math.Max(1, actor.Level), owner) is not { } piece) return null;
        return CorpseItem(piece, _treasureGrade >= 0 ? _treasureGrade : 0);
    }

    /// <summary>
    /// The adventurers' caches (your "random loot areas"): a chest beside about one wilderness camp in eight and one at a creature's
    /// spawn in every dungeon with a warden, at the level of the strongest creature near it.
    /// Opened, a cache gives one or two of the armoury's pieces and some pyreals, and fills again as a chest does.
    /// </summary>
    private int PlaceLootCaches()
    {
        if (_world is null) return 0;
        var population = _world.Population;
        var strongest = population.Actors.Values.Where(a => a.IsCreature && a.Level > 0)
            .GroupBy(a => a.SpawnAt.Cell >> 16).ToDictionary(g => g.Key, g => g.Max(a => a.Level));
        var id = FirstCacheId;
        var camps = 0; var dungeons = 0; var index = 0;
        void Place(Placement at, uint level, string where)
        {
            while (population.Actors.ContainsKey(id)) id++;
            var tier = (uint)Math.Clamp(1 + level / 8, 1, 8);
            population.Add(new WorldActor
            {
                Id = id, Entity = FirstTierChest + tier - 1, Visual = TierChestVisual, Type = ChestType, Name = "Adventurer's Cache",
                At = at, SpawnAt = at, Scale = 1, Level = level, Maximum = 1, Health = 0,
                Description = $"An adventurer's cache {where}: arms and armour for whoever finds it. Double-click to open it; it fills again {ChestRefillMinutes:0} minutes after it is opened.",
            });
            _chests[id] = (tier, level, 0); _caches.Add(id);
            id++;
        }
        foreach (var camp in population.CampSpots)
        {
            // About one camp in eight: a find, not a fixture (64 treasure chests stand in the dungeons and vaults).
            if (index++ % 8 != 3) continue;
            Placement? spot = null;
            var turn = (float)(Random.Shared.NextDouble() * 2 * Math.PI);
            for (var tries = 0; tries < 8 && spot is null; tries++)
            {
                var angle = turn + tries * 0.8f;
                var (cell, x, y) = OutdoorGrid.Offset(camp.Cell, camp.X, camp.Y, MathF.Cos(angle) * CacheDistance, MathF.Sin(angle) * CacheDistance);
                spot = population.Surfaces.OpenLand(cell, x, y);
            }
            if (spot is null) continue;
            var near = population.Actors.Values.Where(a => a.IsCreature && a.Level > 0 && a.WardenOf is null && WorldPopulation.Distance(a.SpawnAt, camp) <= 60)
                .Select(a => a.Level).DefaultIfEmpty(strongest.GetValueOrDefault(camp.Cell >> 16, 1u)).Max();
            Place(spot with { Heading = (byte)Random.Shared.Next(256) }, Math.Max(1u, near), "by a wilderness camp");
            camps++;
        }
        foreach (var (landblock, warden) in _wardens)
        {
            var spawns = population.Actors.Values.Where(a => a.IsCreature && a.WardenOf is null && a.SpawnAt.Cell >> 16 == landblock).ToList();
            if (spawns.Count == 0) continue;
            var at = spawns[Random.Shared.Next(spawns.Count)].SpawnAt with { Heading = 0 };
            var ground = population.Surfaces.NearestGround(at) is { } floor && floor.Cell == at.Cell ? floor : at;
            Place(ground, Math.Max(1u, strongest.GetValueOrDefault(landblock, warden.Level)),
                $"in {population.DungeonList.FirstOrDefault(d => d.Landblock == landblock)?.Name ?? $"dungeon 0x{landblock:X4}"}");
            dungeons++;
        }
        Log.Info($"Adventurer's caches: {camps + dungeons} placed ({camps} by wilderness camps, {dungeons} in dungeons), each with the armoury's pieces at its level.");
        return camps + dungeons;
    }

    /// <summary>A cache's contents for its opener: one or two of the armoury's pieces.</summary>
    private List<SavedItem> CacheItems(uint level, SavedCharacter opener)
    {
        var items = new List<SavedItem>();
        for (var n = 0; n < 1 + Random.Shared.Next(2); n++)
            if (RollArmoury(level, opener) is { } piece) items.Add(CorpseItem(piece, 0));
        return items;
    }

    /// <summary>
    /// The armoury's recipes: each piece from the native materials (@materials) its kind is made of, at the piece's level: a metal
    /// piece of its metal (copper of stone, steel of iron and brimstone, gold of pyreal motes), cloth of the weaver's material,
    /// leather of hide, an elemental sword of steel and its element's reagent, a set's piece of its kind's material and a gemstone.
    /// </summary>
    private int AddArmouryRecipes()
    {
        var catalog = _world!.Population.Crafting;
        Log.Info("Armoury: the installed crafting materials are " + string.Join(", ", catalog.Materials.Values.Select(m => $"{m.Name} (0x{m.CraftTrait:X8})").OrderBy(n => n)) + ".");
        SavedItem? Material(params string[] names) => names.Select(n => catalog.Materials.Values.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(m => m is not null);
        SavedItem? Metal(string name) => name switch
        {
            "Copper" => Material("Copper", "Bronze", "Stone"), "Iron" => Material("Iron"), "Silver" => Material("Silver"),
            "Steel" => Material("Iron"), "Gold" or "Golden" => Material("Gold", "Pyreal Mote"), "Dark" => Material("Dark Metal", "Iron"), _ => null,
        };
        var cloth = Material("Cloth", "Fabric", "Silk", "Cotton", "Wood");
        var leather = Material("Leather", "Hide", "Pelt", "Wood");
        var wood = Material("Wood");
        var hardening = Material("Brimstone", "Coal", "Obsidian");
        var gem = Material("Gemstone", "Crystal");
        var iron = Material("Iron");
        // The element's own reagent: brimstone burns, the acid vial etches, the energy lattice sparks, crystal is cold, obsidian poisons.
        SavedItem? Reagent(ArmouryElement element) => element switch
        {
            ArmouryElement.Fire => Material("Brimstone"), ArmouryElement.Acid => Material("Acid Vial", "Brimstone"),
            ArmouryElement.Lightning => Material("Energy Lattice", "Crystal"), ArmouryElement.Frost => Material("Crystal", "Gemstone"),
            ArmouryElement.Poison => Material("Obsidian", "Acid Vial"), _ => gem,
        };
        SavedItem? Of(string material) => material switch
        {
            "Cloth" or "Cotton" or "Silk" => cloth, "Leather" => leather, _ => Metal(MODAC2.WorldCraft.ArmouryCatalog.BaseMetal(material)), // an alloy of its base metal (1.0.4)
        };
        var added = 0; var skipped = new List<string>();
        foreach (var entry in ArmouryCatalog.All)
        {
            if (!_world.Population.ItemTemplates.ContainsKey(entry.Template)) continue;
            var parts = new List<SavedItem?>();
            if (entry.Set.Length > 0)
            {
                var torso = ArmouryCatalog.All.First(i => i.Set == entry.Set && i.Piece == ArmouryPiece.Torso).Base;
                // A metal variant of a Heavy Plate or Royal Knight set (1 December 2026): its metal's material (Metal, as the swords and shields)
                // and, for steel, the hardening, besides the gemstone every set piece takes.
                // An alloy (1.0.4) of its base metal, and a tempered or dark one hardened as steel is.
                if (entry.Material.Length > 0)
                {
                    parts.Add(Metal(MODAC2.WorldCraft.ArmouryCatalog.BaseMetal(entry.Material)));
                    if (entry.Material is "Steel" or "Blued Steel" or "Darksteel") parts.Add(hardening);
                }
                // Plate (the platemail and the breastplate), hard leather, padded, reinforced (leather and iron), the robe (cloth).
                else if (torso is 0x47000ED7 or 0x470011B3) parts.Add(iron);
                else if (torso == 0x47000FD5) parts.Add(leather);
                else if (torso == 0x47000FDD) { parts.Add(leather); parts.Add(iron); }
                else parts.Add(cloth);
                parts.Add(gem);
            }
            else if (entry.Element != ArmouryElement.None) { parts.Add(iron); parts.Add(hardening); parts.Add(Reagent(entry.Element)); }
            else
            {
                parts.Add(Of(entry.Material));
                if (entry.Material == "Steel") parts.Add(hardening);
            }
            if (entry.Piece is ArmouryPiece.Sword or ArmouryPiece.Shield) parts.Add(wood);
            if (parts.Any(p => p is null)) { skipped.Add(entry.Name); continue; }
            var ingredients = parts.OfType<SavedItem>().DistinctBy(p => p.CraftTrait)
                .Select(p => new CraftIngredient(p.CraftTrait, 1, [], p.Name)).ToArray();
            // Body armour comes out of the forge at CraftedQuality (+2 armour, a higher grade than the same piece found: FoundPercent).
            var recipe = new CraftRecipe(FirstArmouryRecipe + (uint)entry.Index, "Kingsland_Armoury", entry.Name, entry.Text, entry.Level,
                10 + entry.Level * 5, ingredients, [new CraftProduct(entry.Template, 1)], [], FoundArmour(entry) > 0 ? CraftedQuality : 1);
            if (!catalog.AddRecipe(recipe)) { skipped.Add($"{entry.Name} (recipe {recipe.Id} taken)"); continue; }
            added++;
        }
        if (skipped.Count > 0) Log.Warn($"Armoury: {skipped.Count} pieces have no recipe (a material this game's data lacks): {string.Join(", ", skipped.Take(8))}{(skipped.Count > 8 ? ", ..." : "")}.");
        return added;
    }

    /// <summary>The palette picks: every worn piece's looks and every sword's and shield's weapon palette. Read once from portal.dat.</summary>
    private string TintArmoury()
    {
        WornTints.Clear(); HeldTints.Clear();
        var path = Path.Combine(_world!.GameDirectory, "portal.dat");
        if (!File.Exists(path)) return "no tints (portal.dat not found)";
        try
        {
            using var portal = new DatReader(path);
            var legionsData = _world.Population.Skills.Values.Any(skill => skill.Legions);
            var palettes = new Dictionary<(uint, uint), List<(float Intensity, float R, float G, float B)>>();
            List<(float Intensity, float R, float G, float B)> PaletteOf(uint look, uint key) =>
                palettes.TryGetValue((look, key), out var known) ? known : palettes[(look, key)] = ArmouryPalette.Read(portal, look, key, legionsData);
            var weapons = PaletteOf(WeaponPalette, 0x2);
            foreach (var entry in ArmouryCatalog.All)
            {
                if (!_world.Population.ItemTemplates.TryGetValue(entry.Template, out var template)) continue;
                if (entry.Piece is ArmouryPiece.Sword or ArmouryPiece.Shield)
                {
                    if (ArmouryPalette.Nearest(weapons, entry.Primary) is { } pick) HeldTints[entry.Index] = pick;
                    continue;
                }
                if (template.Worn is not { Count: > 0 } worn) continue;
                foreach (var look in worn.Values.Distinct())
                {
                    var picks = new Dictionary<uint, float>();
                    foreach (var (key, colour) in new[] { (0x2u, entry.Primary), (0xEu, entry.Secondary), (0x41000004u, entry.Trim) })
                        if (colour != 0 && ArmouryPalette.Nearest(PaletteOf(look, key), colour) is { } pick) picks[key] = pick;
                    if (picks.Count > 0) WornTints[(entry.Index, look)] = picks;
                }
            }
            return $"{WornTints.Count} worn looks and {HeldTints.Count} swords and shields tinted from the native palettes ({weapons.Count} weapon colours)";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or IndexOutOfRangeException or ArgumentException)
        { Log.Warn($"Armoury: the palettes could not be read ({ex.Message}); the pieces keep their first colour."); return "no tints"; }
    }

    /// <summary>A worn catalog piece's palette picks on one of its looks (key to intensity), else null.</summary>
    internal static IReadOnlyDictionary<uint, float>? WornTint(SavedItem item, uint look) =>
        item.CraftColours ??
        (ArmouryOf(item) is { } entry && WornTints.TryGetValue((entry.Index, look), out var picks) ? picks : null);

    /// <summary>
    /// A catalog sword's or shield's VisualDesc (pack flags 0x102: its visual and global appearance tables, the layout the bodies'
    /// own VisualDesc uses): the weapon palette's pick for its metal and, for an elemental sword, its glow. Null for anything else
    /// (sent as before: flags 2 and the visual).
    /// </summary>
    internal static byte[]? HeldLook(SavedItem item)
    {
        var tables = new Dictionary<uint, Dictionary<uint, float>>();
        var entry = ArmouryOf(item);
        if (item.CraftColours is { Count: > 0 } colours && IsShield(item))
            tables[WeaponPalette] = colours;
        else if (entry is not null && HeldTints.TryGetValue(entry.Index, out var tint))
            tables[WeaponPalette] = new() { [0x2] = tint };
        var glow = entry?.Element switch
        {
            ArmouryElement.Fire => 0.5f, ArmouryElement.Acid => 0.25f, ArmouryElement.Poison => 0.15f, ArmouryElement.Frost => 0.75f,
            ArmouryElement.Lightning => 1f, _ => -1f,
        };
        if (glow >= 0) tables[ItemEffectTable] = new() { [ItemEffectKey] = glow };
        if (tables.Count == 0) return null;
        return Appearance.ItemVisualDesc(item.Visual, tables);
    }

    /// <summary>An elemental sword's share of a blow (a fifth, at least 1 point), and its element; 0 for any other weapon.</summary>
    internal static (double Extra, ArmouryElement Element) ElementalShare(SavedCharacter striker, SavedItem? weapon, double dealt) =>
        !striker.GameMaster && dealt > 0 && ArmouryOf(weapon) is { Element: not ArmouryElement.None } entry
            ? (Math.Max(1, Math.Round(dealt * 0.2, MidpointRounding.AwayFromZero)), entry.Element) : (0, ArmouryElement.None);
}

/// <summary>
/// Native appearance palettes, including inherited palettes. Legions adds a priority to each material and mesh replacement atom.
/// The 2002 archive uses the older layout without priorities.
/// </summary>
internal static class ArmouryPalette
{
    public static List<(float Intensity, float R, float G, float B)> Read(DatReader portal, uint table, uint wanted, bool legions) =>
        legions ? ReadLegions(portal, table, wanted) : ReadClassic(portal, table, wanted);

    private static List<(float Intensity, float R, float G, float B)> ReadLegions(DatReader portal, uint table, uint wanted)
    {
        var seen = new HashSet<uint>();
        List<(float, float, float, float)>? Visit(uint id)
        {
            var record = new DataId(id);
            if (!seen.Add(id) || !portal.contains(record)) return null;
            try
            {
                using var data = portal.getFileReader(record);
                var appearance = new AppearanceTable(data);
                if (appearance.atoms.TryGetValue(wanted, out var entries))
                {
                    var colours = new List<(float, float, float, float)>();
                    foreach (var entry in entries)
                        foreach (var atom in entry.materialModifiers)
                            if (Colour(portal, atom.modifierDid.id) is { } colour)
                                colours.Add((entry.intensity, colour.R, colour.G, colour.B));
                    if (colours.Count > 0) return colours;
                }
                foreach (var inherited in appearance.baseAppearance)
                    if (Visit(inherited) is { Count: > 0 } colours) return colours;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                // An unreadable look can still use the item's default colour.
            }
            return null;
        }
        return Visit(table) ?? [];
    }

    // The 2002 layout stores four words per material atom, two per mesh replacement and three per icon atom.
    private static List<(float Intensity, float R, float G, float B)> ReadClassic(DatReader portal, uint table, uint wanted)
    {
        var seen = new HashSet<uint>();
        List<(float, float, float, float)>? Visit(uint id)
        {
            if (!seen.Add(id) || !portal.contains(new DataId(id))) return null;
            var bytes = portal.readFileBytes(new DataId(id));
            var w = new uint[bytes.Length / 4]; Buffer.BlockCopy(bytes, 0, w, 0, w.Length * 4);
            if (w.Length < 3) return null;
            var at = 1;
            var bases = w[(at + 1)..(at + 1 + (int)w[at])]; at += 1 + bases.Length;
            var keys = (int)(w[at++] & 0xFFFFFF);
            List<(float, float, float, float)>? own = null;
            for (var k = 0; k < keys && at < w.Length; k++)
            {
                var key = w[at++]; var count = (int)w[at++];
                for (var c = 0; c < count; c++)
                {
                    var intensity = BitConverter.UInt32BitsToSingle(w[at++]); var atoms = (int)w[at++];
                    var modifiers = new List<uint>();
                    for (var m = 0; m < atoms; m++, at += 4) modifiers.Add(w[at + 1]);
                    if (w[at++] != 0) return own; // opacity atoms: a layout this reader does not know
                    at += 2 * (int)w[at] + 1;
                    if (w[at] != 0 || w[at + 1] != 0) return own;
                    at += 3 + 3 * (int)w[at + 2];
                    if (key != wanted) continue;
                    own ??= new();
                    foreach (var modifier in modifiers)
                        if (Colour(portal, modifier) is { } colour) own.Add((intensity, colour.R, colour.G, colour.B));
                }
            }
            if (own is { Count: > 0 }) return own;
            foreach (var b in bases) if (Visit(b) is { Count: > 0 } found) return found;
            return null;
        }
        return Visit(table) ?? new();
    }

    private static (float R, float G, float B)? Colour(DatReader portal, uint modifier)
    {
        if (!portal.contains(new DataId(modifier))) return null;
        try
        {
            using var reader = portal.getFileReader(new DataId(modifier));
            var property = new MaterialModifier(reader).properties.FirstOrDefault(p => p.dataType == RMDataType.COLOR);
            return property is null ? null : (property.valColor.r, property.valColor.g, property.valColor.b);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or IndexOutOfRangeException or ArgumentException or EndOfStreamException or NullReferenceException)
        { return null; }
    }

    /// <summary>The intensity whose colour is nearest <paramref name="rgb"/> (0xRRGGBB), weighted for the eye; null for an empty palette.</summary>
    public static float? Nearest(List<(float Intensity, float R, float G, float B)> palette, uint rgb)
    {
        if (palette.Count == 0) return null;
        float r = ((rgb >> 16) & 0xFF) / 255f, g = ((rgb >> 8) & 0xFF) / 255f, b = (rgb & 0xFF) / 255f;
        return palette.OrderBy(e => 2 * (e.R - r) * (e.R - r) + 4 * (e.G - g) * (e.G - g) + 3 * (e.B - b) * (e.B - b)).First().Intensity;
    }
}
