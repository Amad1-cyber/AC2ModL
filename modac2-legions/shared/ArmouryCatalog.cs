namespace MODAC2.WorldCraft;

public enum ArmouryPiece { Sword, Shield, Torso, Legs, Feet, Hands, Head, Shoulders }
public enum ArmouryElement { None, Fire, Acid, Lightning, Frost, Poison }

/// <summary>A headpiece's shape: drawn by the Remastery copies' records (tools/Remaster/Headgear.cs). The last three wear Turbine's own
/// unused 2002 helmets (0x06000E44, 0x06000E42, 0x06000E46) over a skull cap, recoloured; the others are Kingsland's.</summary>
public enum HeadShape { None, Coif, Hood, Hat, GreatHelm, Sallet, Armet, CrownedHelm, Crested, Winged, Horned }

/// <summary>One of Kingsland's authored arms and armour (0.4.77): a native 2002 item's definition under its own name, material,
/// colours (0xRRGGBB) and armour.</summary>
public sealed record ArmouryItem(int Index, string Name, ArmouryPiece Piece, uint Base, uint Mask, int Armour, int MaterialBonus,
    uint Primary, uint Secondary, uint Trim, uint Level, string Text, string Set, string Material, ArmouryElement Element, HeadShape Head)
{
    /// <summary>The server's template (and recipe) id for it.</summary>
    public uint Template => ArmouryCatalog.FirstTemplate + (uint)Index;
    /// <summary>Its place among the headpieces (-1: not one).</summary>
    public int HeadIndex { get; internal set; } = -1;
    /// <summary>The bodies it is made for (Apparel keys): a set's pieces are for men and women of the humans, the rest for all.</summary>
    public uint[] Bodies { get; internal set; } = [];
}

/// <summary>
/// Kingsland's armoury (0.4.77, your "iron knight shield, copper knight shield...", "Create armors for player male humans and
/// females" and the material loot): the squire swords and knight shields of five metals, the elemental squire swords, the
/// hauberks and headgear of every material, and fifty named sets of six pieces. Shared by the server (templates, loot, crafting,
/// colours) and the Remastery tool (the headpieces' records), so the two never disagree.
/// </summary>
public static class ArmouryCatalog
{
    public const uint FirstTemplate = 0x4F000600;
    /// <summary>A knight shield's armour before its metal's bonus: the kite shield's (content/combat.json).</summary>
    public const int ShieldArmour = 8;
    public const uint HeadgearBase = 0x470011B8, SquireSword = 0x47000F11, KiteShield = 0x47000FF2;
    public const uint FirstAppearance = 0x2008C200, FirstMesh = 0x0608C200, FirstMaterial = 0x3108C200, FirstModifier = 0x3008C200,
        FirstTexture = 0x4008C200, FirstSurface = 0x4110C200;
    public static readonly uint[] AllBodies = [0x1001, 0x2001, 0x1002, 0x2002, 0x1004, 0x2004];
    public static readonly uint[] Humans = [0x1001, 0x2001];

    public static IReadOnlyList<ArmouryItem> All { get; }
    public static IReadOnlyList<ArmouryItem> Headgear { get; }
    /// <summary>(headpiece, body) to its slot: the worn look is FirstAppearance + slot, its mesh FirstMesh + slot.</summary>
    private static readonly Dictionary<(int Head, uint Body), uint> Slots = new();
    public static int HeadSlots => Slots.Count;
    private static readonly Dictionary<string, ArmouryItem> ByName = new(StringComparer.OrdinalIgnoreCase);

    // Platemail, Darkfoe breastplate, hard leather, padded, reinforced and robe: the human pieces of the 2002 data.
    private static readonly Dictionary<char, (uint Torso, uint Legs, uint Feet, uint Hands)> Styles = new()
    {
        ['P'] = (0x47000ED7, 0x47000ED8, 0x47000EDA, 0x47000ED9),
        ['B'] = (0x470011B3, 0x47000ED8, 0x47000EDA, 0x47000ED9),
        ['L'] = (0x47000FD5, 0x47000FD6, 0x47000FD8, 0x47000FD7),
        ['Q'] = (0x47000FD9, 0x47000FDA, 0x47000EFA, 0x47000FDB),
        ['R'] = (0x47000FDD, 0x47000FDE, 0x47000FE0, 0x47000FDF),
        ['O'] = (0x47000EDB, 0, 0x47000EFA, 0x47000FDB),
    };

    /// <summary>A set; <paramref name="Helm"/> is its helm's own metal where the body's colour is cloth or paint, and
    /// <paramref name="Lower"/> the colour of its leggings, boots and gloves where they differ from the torso (0: the set's).</summary>
    private sealed record SetRow(string Name, string Prefix, char Style, string Torso, HeadShape Head, uint Primary, uint Secondary, uint Trim, int Armour, string Words, uint Helm = 0, uint Lower = 0);

    private static readonly SetRow[] Sets =
    [
        // Heavy Plate & Royal Knight
        new("Sun-Crested Paladin Plate", "Sun-Crested Paladin", 'P', "Breastplate", HeadShape.Crested, 0xF0F0EC, 0xD4AF37, 0xF8F8F4, 22, "Gleaming white-enamel steel etched with gold sunburst motifs and a flowing white surcoat."),
        new("Gothic Fluted Harness", "Gothic Fluted", 'P', "Breastplate", HeadShape.Sallet, 0xB8C0C8, 0x6A7078, 0xD0D6DC, 21, "High-medieval plate with intricate ridged steel, pointed sabatons, and a visored sallet helm."),
        new("Sovereign's Gilded Regalia", "Sovereign's Gilded", 'B', "Cuirass", HeadShape.CrownedHelm, 0xB8862B, 0xFFD24A, 0x8B0A1A, 22, "Ceremonial royal armor crafted from burnished bronze and gold-inlaid steel with a crimson velvet cape."),
        new("Ironclad Juggernaut Plate", "Ironclad Juggernaut", 'P', "Breastplate", HeadShape.GreatHelm, 0x3A3A3E, 0x55555B, 0x2A2A2C, 24, "Extra-thick, riveted dark iron plates built for frontline siege breakers, featuring a flat-topped great helm."),
        new("Silverwing Griffon Armor", "Silverwing Griffon", 'P', "Breastplate", HeadShape.Armet, 0xB8C8DC, 0xA8B8D0, 0xE0E8F0, 21, "Feather-engraved mithril plate with winged pauldrons and a beak-shaped armet visor."),
        new("Bastion Tower Armor", "Bastion Tower", 'P', "Breastplate", HeadShape.Armet, 0x8C949C, 0x6C747C, 0xA8B0B8, 24, "Heavy interlocking steel plates designed to pair with a tower shield, complete with reinforced asymmetrical shoulder guards."),
        new("Lionheart Crusader Mail-and-Plate", "Lionheart Crusader", 'B', "Hauberk", HeadShape.GreatHelm, 0xF4F4F0, 0x9CA4AC, 0xB5A642, 20, "A heavy hauberk layered beneath a white tabard, steel breastplate, and a brass-trimmed great helm.", 0x9CA4AC),
        new("Ivory Sentinel Plate", "Ivory Sentinel", 'P', "Breastplate", HeadShape.Armet, 0xFFFFF0, 0xF2F0E8, 0xE6E0D0, 21, "Smooth, seamless white-steel armor with minimal joints, worn by silent palace guardians."),
        new("Heraldic Tourney Harness", "Heraldic Tourney", 'P', "Breastplate", HeadShape.GreatHelm, 0x2A52BE, 0xFFD700, 0xC8102E, 19, "Brightly painted steel plates adorned with tournament crests, jousting rondels, and a frog-mouth helm.", 0xAAB2BA),
        new("Oathkeeper's Bronze Cuirass", "Oathkeeper's Bronze", 'B', "Cuirass", HeadShape.Crested, 0x4F8F80, 0x2F5F55, 0xB08D57, 19, "Heavy cast-bronze armor engraved with ancient vows, paired with segmented faulds and greaves."),
        // Light, Scout & Rogue
        new("Shadowweave Brigandine", "Shadowweave", 'R', "Brigandine", HeadShape.Hood, 0x2E2E30, 0x6B4A32, 0x8A9096, 10, "Darkened canvas lined with hidden steel plates, paired with a hooded cowl and silent soft-soled boots.", Lower: 0x1E1E20),
        new("Whisperleaf Ranger Leathers", "Whisperleaf Ranger", 'L', "Jerkin", HeadShape.Hood, 0x2F5A35, 0x6B4A2F, 0xD8C8A0, 9, "Supple forest-green boiled leather reinforced with leaf-shaped rawhide spaulders and a deep cloak.", Lower: 0x6B4A2F),
        new("Nightblade Studded Jerkin", "Nightblade Studded", 'L', "Jerkin", HeadShape.Hood, 0x2B2B2D, 0x5A3E2A, 0x3C3F44, 10, "Fitted black leather studded with blackened iron rivets, fingerless gauntlets, and throwing-knife bandoliers.", Lower: 0x2E2824),
        new("Strider's Quilted Gambeson", "Strider's Quilted", 'Q', "Gambeson", HeadShape.Hat, 0x3E6B3A, 0xC8BCA0, 0x6E4A2E, 8, "Thick, breathable padded linen worn under a weathered leather jerkin for long-distance travel.", Helm: 0x6E4A2E, Lower: 0x5A4030),
        new("Swashbuckler's Buff Coat", "Swashbuckler's Buff", 'L', "Coat", HeadShape.Hat, 0xB8732A, 0x6B4A32, 0xC8B48A, 9, "Heavy, slash-resistant oiled suede coat paired with a single steel vambrace and a wide-brimmed hat.", Helm: 0x5A3E2A, Lower: 0x4A3A30),
        new("Duneswalker Linen & Scale", "Duneswalker", 'R', "Scale Vest", HeadShape.Hood, 0xD8C8A0, 0xC8A040, 0x8A6A48, 10, "Flowing sand-colored robes layered over a lightweight brass scale vest and wrapped face scarf.", Helm: 0xE4D8BC, Lower: 0x7A5A3C),
        new("Falconer's Boiled Leather", "Falconer's Boiled", 'L', "Jerkin", HeadShape.Hat, 0x80461B, 0x5C3317, 0xA0522D, 9, "Hardened russet leather molded to the torso with a thick, reinforced right gauntlet for perching birds of prey."),
        new("Jack-of-Plates Outlaw Rig", "Jack-of-Plates Outlaw", 'R', "Vest", HeadShape.Coif, 0x8B7D6B, 0x5A5A60, 0x6E6452, 11, "A patched, rugged cloth vest sewn with overlapping square iron plates, built for versatility and easy repair."),
        new("Mistwalker Elven Silk-Mail", "Mistwalker Elven", 'R', "Silk-Mail", HeadShape.Coif, 0xA8C0D8, 0x8FA8C8, 0xD0DCE8, 12, "Feather-light, silvery-blue chainmail woven so finely it resembles liquid silk beneath tailored tunics."),
        new("Crimson Corsair Coat", "Crimson Corsair", 'L', "Coat", HeadShape.Hat, 0x8B1A1A, 0xB5A642, 0x5A0F0F, 9, "Salt-stained red leather longcoat reinforced with salvaged brass buckles and minimal chainmail sleeves."),
        // Dark, Cursed & Occult
        new("Dreadlord's Abyssal Plate", "Dreadlord's Abyssal", 'P', "Breastplate", HeadShape.Horned, 0x141418, 0xFF4500, 0x2A1A1A, 23, "Jagged, obsidian-black steel forged with demon-horn pauldrons and glowing ember-lit visor slits."),
        new("Bone-Reaper Ossuary Armor", "Bone-Reaper Ossuary", 'P', "Breastplate", HeadShape.Armet, 0xE3DAC9, 0x4A4A4E, 0x6A6458, 20, "Heavy iron plates fused with bleached monster ribs, skull-shaped knee poleyns, and a tattered shroud."),
        new("Blood-Knight's Crimson Harness", "Blood-Knight's Crimson", 'P', "Breastplate", HeadShape.GreatHelm, 0x8A0303, 0x1A1A1A, 0x5C0000, 22, "Deep lacquered red plate armor veined with black iron and shaped like flayed musculature."),
        new("Blighted Plague-Iron", "Blighted Plague-Iron", 'P', "Breastplate", HeadShape.Hood, 0x5F7F4F, 0x8B4513, 0x3F4F2F, 18, "Rusted, pitted green-patina steel leaking dark mist, worn with a beaked leather mask."),
        new("Wraith-Chain Hauberk", "Wraith-Chain", 'R', "Hauberk", HeadShape.Coif, 0x202024, 0x4A4A50, 0x8A8070, 14, "Spectral, weightless blackened links that rattle softly and drape over decaying funeral wrappings."),
        new("Soul-Forged Runic Iron", "Soul-Forged Runic", 'P', "Breastplate", HeadShape.GreatHelm, 0x3A3A3C, 0x8A2BE2, 0x2A2A2C, 21, "Cold, gray-black pig iron carved with glowing violet binding runes across the chest and gauntlets."),
        new("Vampiric Bat-Wing Plate", "Vampiric Bat-Wing", 'P', "Breastplate", HeadShape.Winged, 0x191970, 0x0F0F3A, 0x2E2E6E, 20, "Sleek, midnight-blue steel featuring scalloped, wing-like vambraces and a high-collared gorget."),
        new("Penitent's Barbed Iron", "Penitent's Barbed", 'P', "Breastplate", HeadShape.Armet, 0x6B4E3A, 0x4A4A4A, 0x8B5A3C, 21, "Heavy iron armor wrapped in rusted chains and inward-facing spikes, worn by zealous flagellants."),
        new("Ashen Cultist Robes & Mail", "Ashen Cultist", 'O', "Robes", HeadShape.Hood, 0x5A5A5A, 0x2A2A2A, 0x3A3A3A, 10, "Charred gray vestments draped over a soot-blackened chainmail shirt and an iron death-mask."),
        new("Gargoyle Stone-Plate", "Gargoyle Stone", 'P', "Breastplate", HeadShape.Horned, 0x7A7A72, 0x5E5E58, 0x9A9A90, 23, "Carved, weathered gray-stone plates animated by dark magic, complete with horned stone pauldrons."),
        // Arcane, Elemental & Mystical
        new("Archmage's Runic Robes & Gorget", "Archmage's Runic", 'O', "Robes", HeadShape.Hood, 0x4B0082, 0xD4AF37, 0x2E0854, 10, "Heavy velvet wizard robes reinforced with a gilded, spell-warded steel collar and bracers."),
        new("Starlight Astral Plate", "Starlight Astral", 'P', "Breastplate", HeadShape.Crested, 0x2E1A6E, 0xC0C0D8, 0x1A1040, 21, "Deep indigo steel speckled with shimmering celestial silver, featuring crescent-moon shoulder guards."),
        new("Cinder-forged Magma Plate", "Cinder-forged Magma", 'P', "Breastplate", HeadShape.GreatHelm, 0x1E1A18, 0xFF6A00, 0x3A2A20, 22, "Cracked black volcanic rock armor held together by glowing veins of molten orange metal."),
        new("Frostbound Glacier Mail", "Frostbound Glacier", 'R', "Scale Mail", HeadShape.Coif, 0xBFE6F5, 0xF5F5F5, 0xA0D0E8, 15, "Pale ice-blue scale armor rimmed with white fur and perpetual rime frost."),
        new("Stormcaller's Copper Laminar", "Stormcaller's Copper", 'R', "Laminar", HeadShape.Sallet, 0xB87333, 0xB5A642, 0x6C8E7A, 15, "Overlapping bands of tarnished copper and brass designed to channel lightning across the wearer's frame."),
        new("Verdant Bark-Plate", "Verdant Bark", 'L', "Breastplate", HeadShape.Crested, 0x5A4632, 0x4A6B2A, 0x9ACD32, 16, "Living ironwood plates grown into the shape of a cuirass, sprouted with moss and glowing forest fungi."),
        new("Chronomancer's Clockwork Harness", "Chronomancer's Clockwork", 'R', "Harness", HeadShape.Armet, 0xB5A642, 0x8C949C, 0x6B5A2A, 17, "Intricate brass and steel plates featuring interlocking gears, hourglass motifs, and an eyepiece visor."),
        new("Feywild Iridescent Scale", "Feywild Iridescent", 'L', "Scale Vest", HeadShape.Winged, 0x40C0B0, 0xB060D0, 0xF0A0D0, 12, "Armor crafted from shifting, rainbow-hued insect carapaces and shimmering butterfly-wing cloaks."),
        new("Spellbreaker's Anti-Magic Mail", "Spellbreaker's Anti-Magic", 'R', "Mail", HeadShape.Coif, 0x6E6E70, 0x5A5A5C, 0x808082, 15, "Dull, lead-lined chainmail inscribed with nullification sigils to ground incoming arcane energy."),
        new("Crystal-Heart Golem Plate", "Crystal-Heart Golem", 'P', "Breastplate", HeadShape.GreatHelm, 0xA0A8B8, 0x40E0D0, 0x8890A0, 23, "Heavy quartz-embedded steel with a massive glowing gemstone set into the center of the breastplate."),
        // Tribal, Beast & Cultural
        new("Dragonscale Sovereign Mail", "Dragonscale Sovereign", 'R', "Mail", HeadShape.Horned, 0xDC143C, 0x1E1E1E, 0x8B0000, 20, "Overlapping, fireproof crimson dragon scales riveted onto blackened steel backing."),
        new("Valkyrie Winged Mail", "Valkyrie", 'R', "Mail", HeadShape.Winged, 0xD8D8E0, 0xC8B89A, 0xC9A227, 16, "Polished silver chainmail paired with a winged nasal helm, fur-trimmed cloak, and embossed belt."),
        new("Berserker's Bear-Pelt Harness", "Berserker's Bear-Pelt", 'L', "Harness", HeadShape.Hood, 0x5C4033, 0x4A4A4E, 0x3A2A1E, 11, "Minimalist iron chest straps worn beneath a massive, ferocious cave-bear pelt and wolf-fang necklace."),
        new("Samurai-Inspired Oni Lacquer", "Oni Lacquered", 'R', "Cuirass", HeadShape.Horned, 0xB22222, 0x141414, 0x8B0000, 17, "Segmented red-and-black lacquered iron plates bound with silk cords and a fierce horned demon mask."),
        new("Dwarven Runesteel Bulwark", "Dwarven Runesteel", 'P', "Breastplate", HeadShape.Crested, 0x70767C, 0xD4AF37, 0x50565C, 23, "Squat, interlocking geometric plates of heavy gray steel etched with ancestral clan runes and gold trim."),
        new("Nomad's Mirror-Plate", "Nomad's Mirror", 'Q', "Coat", HeadShape.Coif, 0x8B6B4A, 0xD0D4D8, 0x6B4E32, 12, "A quilted coat reinforced with four polished round steel discs (mirrors) strapped over the chest, back, and sides."),
        new("Chitinous Mire-Crawler Armor", "Chitinous Mire-Crawler", 'L', "Carapace", HeadShape.Crested, 0x3B4A2A, 0x6B5A3A, 0x1A1A14, 13, "Scavenged, segmented giant-insect shells bound together with sinew and waterproof pitch."),
        new("Steppe Horse-Lord Lamellar", "Steppe Horse-Lord", 'R', "Lamellar", HeadShape.Sallet, 0x5A5A60, 0x8B2500, 0x4A4A50, 15, "Hundreds of small, laced iron plaques allowing full flexibility for mounted archery."),
        new("Kraken-Hide Sea Plate", "Kraken-Hide Sea", 'P', "Breastplate", HeadShape.GreatHelm, 0x8C7853, 0x1C2E4A, 0x6A7A6A, 19, "Barnacle-encrusted bronze armor layered over waterproof, dark-blue sea-monster leather."),
        new("Gilded Sun-Empire Jaguar Armor", "Gilded Sun-Empire Jaguar", 'Q', "Tunic", HeadShape.Crested, 0x2E8B57, 0xD4AF37, 0xE8DCC0, 10, "Quilted cotton armor covered in vibrant feathers, gold medallions, and a carved wooden jaguar helm."),
    ];

    /// <summary>Every set's name: the fifty named sets, then the metal variants of the ten Heavy Plate and Royal Knight sets.</summary>
    public static IReadOnlyList<string> SetNames { get; private set; } = [];

    /// <summary>How many of the named sets (the first, in <c>Sets</c> order) are Heavy Plate and Royal Knight sets: the ones forged in each metal.</summary>
    public const int HeavySets = 10;

    /// <summary>
    /// The metals a Heavy Plate or Royal Knight set is forged in (1 December 2026, your "Create armors for player male humans and females
    /// (for enable craftmanship) of iron/copper/silver/steel/gold // assorted mineral coloring, iron silver, copper brown, silver is silver
    /// grey, steel is shiny grey, and gold is yellow orange metal shine"): the metal's name, its colours (body, second, trim), and the
    /// armour it takes from the set's own (copper 4 less, iron 3, silver 2, steel 1, gold the set's own).
    /// </summary>
    public static readonly (string Name, uint Primary, uint Secondary, uint Trim, int Bonus)[] SetMetals =
    [
        ("Copper", 0xB87333, 0x8A5426, 0xD38B52, 2),   // brown copper
        ("Iron", 0x7A7E86, 0x575B62, 0xA4A8AE, 3),     // dull iron silver
        ("Silver", 0xC9CDD3, 0xA3A8AF, 0xE9ECEF, 4),   // silver grey
        ("Steel", 0xACB5BE, 0x828B94, 0xDEE4E9, 5),    // shiny grey
        ("Gold", 0xE9A81A, 0xC98410, 0xFFD24A, 6),     // yellow-orange metal shine
    ];

    /// <summary>
    /// The alloys the same sets are forged in too (1.0.4, your "add multiple amounts of armor colorings, based on alloy metalurgy"): each
    /// alloy's name, the installed forge metal it is worked from (<see cref="BaseMetal"/>: what its recipe takes and its salvage gives back),
    /// what it is, its colours (body, second, trim) and its armour bonus, between its metals'. Appended after the five metals' variants, so
    /// every earlier piece keeps its template id.
    /// </summary>
    public static readonly (string Name, string Of, string Words, uint Primary, uint Secondary, uint Trim, int Bonus)[] SetAlloys =
    [
        ("Bronze", "Copper", "bronze, copper hardened with tin, in its warm brown", 0xCD7F32, 0x8C5A2B, 0xE3A869, 3),
        ("Brass", "Copper", "brass, copper alloyed with zinc, in its bright yellow", 0xC9A93E, 0x8E7F2E, 0xE6D27A, 3),
        ("Electrum", "Silver", "electrum, gold and silver alloyed, in its pale gold", 0xD8C88A, 0xB6A66A, 0xF1E6B8, 5),
        ("Rose Gold", "Gold", "rose gold, gold alloyed with copper, in its pink sheen", 0xC48A86, 0x9A5E5C, 0xE8B9B3, 5),
        ("Blued Steel", "Iron", "blued steel, tempered in the fire to a deep blue", 0x3E5A7A, 0x2C4058, 0x8FA6BF, 5),
        ("Darksteel", "Dark", "darksteel, iron alloyed with the dark metal, nearly black", 0x2F3236, 0x1D1F22, 0x6A7078, 6),
    ];

    /// <summary>The metal an armoury material is worked from: an alloy's base metal (<see cref="SetAlloys"/>), else the material itself.</summary>
    public static string BaseMetal(string material)
    {
        foreach (var alloy in SetAlloys) if (alloy.Name.Equals(material, StringComparison.OrdinalIgnoreCase)) return alloy.Of;
        return material;
    }

    static ArmouryCatalog()
    {
        var all = new List<ArmouryItem>();
        void Add(string name, ArmouryPiece piece, uint baseEntity, uint mask, int armour, int bonus, uint primary, uint secondary, uint trim,
            uint level, string text, string set = "", string material = "", ArmouryElement element = ArmouryElement.None, HeadShape head = HeadShape.None)
        {
            var item = new ArmouryItem(all.Count, name, piece, baseEntity, mask, armour, bonus, primary, secondary, trim, level, text, set, material, element, head)
            { Bodies = set.Length > 0 || piece is ArmouryPiece.Torso or ArmouryPiece.Legs or ArmouryPiece.Feet or ArmouryPiece.Hands ? Humans : AllBodies };
            all.Add(item);
        }

        // The five metals, weakest to best (your "from what is more dependant the more damage it does").
        (string Name, string Adjective, uint Colour, int Bonus, uint Level)[] metals =
        [
            ("Copper", "Copper", 0xB87333, 2, 2), ("Iron", "Iron", 0x5A5A5F, 3, 5), ("Silver", "Silver", 0xD8DCE2, 4, 8),
            ("Steel", "Steel", 0x9FA6AD, 5, 11), ("Gold", "Golden", 0xE6B422, 6, 15),
        ];
        foreach (var metal in metals)
            Add($"{metal.Adjective} Squire Sword", ArmouryPiece.Sword, SquireSword, 0x40, -1, metal.Bonus, metal.Colour, 0, 0, metal.Level,
                $"A squire's sword forged of {metal.Name.ToLowerInvariant()}: +{metal.Bonus} damage a blow over a plain blade (copper +2, iron +3, silver +4, steel +5, gold +6).",
                material: metal.Name);
        (string Name, ArmouryElement Element, uint Colour, string Words)[] elements =
        [
            ("Fire Elemental", ArmouryElement.Fire, 0xD42A2A, "Flames run along its steel"),
            ("Acid", ArmouryElement.Acid, 0x6BBF3A, "Its edge weeps a hissing green acid"),
            ("Lightning", ArmouryElement.Lightning, 0xA4A8E0, "Sparks crawl along its blade"),
            ("Icy", ArmouryElement.Frost, 0xD8E8F4, "Rime frost never melts from its blade"),
            ("Poison", ArmouryElement.Poison, 0x5A2A8A, "Its fuller is wet with a violet venom"),
        ];
        foreach (var e in elements)
            Add($"{e.Name} Squire Sword", ArmouryPiece.Sword, SquireSword, 0x40, -1, 5, e.Colour, 0, 0, 14,
                $"{e.Words}: a steel squire's sword (+5 damage) whose every blow also does a fifth more as {Describe(e.Element)} damage.",
                material: "Steel", element: e.Element);
        foreach (var metal in metals)
            Add($"{metal.Name} Knight Shield", ArmouryPiece.Shield, KiteShield, 0x80, ShieldArmour, metal.Bonus, metal.Colour, 0, 0, metal.Level + 1,
                $"A knight's kite shield faced with {metal.Name.ToLowerInvariant()}: {ShieldArmour + metal.Bonus} armour ({ShieldArmour} for the kite shield, +{metal.Bonus} for its metal: copper +2, iron +3, silver +4, steel +5, gold +6) and a better chance to block.",
                material: metal.Name);

        // Hauberks of every material, cloth to gold (your "platemail hauberks, silver, iron, copper, steel, gold, leather, cotton, silk, cloth").
        (string Name, uint Base, uint Colour, uint Trim, int Armour, uint Level)[] hauberks =
        [
            ("Cloth Hauberk", 0x47000FD9, 0xB4AA96, 0x8C8270, 3, 1), ("Cotton Hauberk", 0x47000FD9, 0xEDE8DA, 0xC8C0AA, 4, 2),
            ("Silk Hauberk", 0x47000FD9, 0xE6D9B3, 0xB0904A, 5, 4), ("Leather Hauberk", 0x47000FD5, 0x80542A, 0x5A3A1C, 7, 5),
            ("Copper Platemail Hauberk", 0x47000ED7, 0xB87333, 0x8A5426, 12, 8), ("Iron Platemail Hauberk", 0x47000ED7, 0x5A5A5F, 0x3A3A3E, 14, 11),
            ("Silver Platemail Hauberk", 0x47000ED7, 0xD8DCE2, 0xB0B4BA, 16, 14), ("Steel Platemail Hauberk", 0x47000ED7, 0x9FA6AD, 0x6C737A, 18, 17),
            ("Gold Platemail Hauberk", 0x47000ED7, 0xE6B422, 0xB08A1A, 20, 21),
        ];
        foreach (var h in hauberks)
        {
            var material = h.Name.Split(' ')[0];
            Add(h.Name, ArmouryPiece.Torso, h.Base, 0x2, h.Armour, 0, h.Colour, h.Trim, h.Trim, h.Level,
                $"A hauberk of {material.ToLowerInvariant()}, in its natural colour.", material: material);
        }

        // Headgear and boots (your "iron coifs, metal steel coif, silver coif, golden coifs, and leather hats, leather boots, cotton
        // hoodies, cloth hoodies, and 1 full metal steel helmet").
        Add("Iron Coif", ArmouryPiece.Head, HeadgearBase, 0x1, 6, 0, 0x5A5A5F, 0x45454A, 0x3A3A3E, 5, "A coif of riveted iron mail.", material: "Iron", head: HeadShape.Coif);
        Add("Silver Coif", ArmouryPiece.Head, HeadgearBase, 0x1, 7, 0, 0xD8DCE2, 0xB8BCC4, 0xA0A4AA, 8, "A coif of bright silver mail.", material: "Silver", head: HeadShape.Coif);
        Add("Steel Coif", ArmouryPiece.Head, HeadgearBase, 0x1, 8, 0, 0x9FA6AD, 0x80878E, 0x6C737A, 11, "A coif of fine steel mail.", material: "Steel", head: HeadShape.Coif);
        Add("Golden Coif", ArmouryPiece.Head, HeadgearBase, 0x1, 9, 0, 0xE6B422, 0xC89A1C, 0xB08A1A, 15, "A coif of gilded mail.", material: "Gold", head: HeadShape.Coif);
        Add("Steel Full Helmet", ArmouryPiece.Head, HeadgearBase, 0x1, 11, 0, 0x9FA6AD, 0x80878E, 0x5E656C, 17, "A full helmet of steel plate, closed all round, with a visor slit.", material: "Steel", head: HeadShape.Armet);
        Add("Leather Hat", ArmouryPiece.Head, HeadgearBase, 0x1, 3, 0, 0x80542A, 0x6A4422, 0x4A2E14, 3, "A wide-brimmed hat of tanned leather.", material: "Leather", head: HeadShape.Hat);
        Add("Cotton Hoodie", ArmouryPiece.Head, HeadgearBase, 0x1, 2, 0, 0xEDE8DA, 0xD8D2C2, 0xC8C0AA, 1, "A soft hood of undyed cotton.", material: "Cotton", head: HeadShape.Hood);
        Add("Cloth Hoodie", ArmouryPiece.Head, HeadgearBase, 0x1, 2, 0, 0xB4AA96, 0x9C9280, 0x8C8270, 1, "A plain hood of homespun cloth.", material: "Cloth", head: HeadShape.Hood);
        Add("Leather Boots", ArmouryPiece.Feet, 0x47000FDC, 0x10, 4, 0, 0x80542A, 0x5A3A1C, 0x4A2E14, 3, "Boots of tanned leather, in its natural colour.", material: "Leather");

        // A set: torso, leggings (not with a robe, which keeps the legs free), boots, gloves, helm and shoulderwear. `material` is the metal of
        // a metal variant ("" for the fifty named sets, whose colours are their own).
        void AddSet(SetRow set, string material)
        {
            var (torso, legs, feet, hands) = Styles[set.Style];
            var plate = set.Style is 'P' or 'B';
            var level = (uint)Math.Clamp(set.Armour * 2 - 8, 3, 45);
            var robe = set.Style == 'O';
            int Part(double share) => Math.Max(1, (int)Math.Round(set.Armour * share));
            var words = $"{set.Words} Part of the {set.Name} ({(robe ? 5 : 6)} pieces).";
            void Piece(string noun, ArmouryPiece piece, uint baseEntity, uint mask, int armour, HeadShape head = HeadShape.None)
            {
                var colour = head != HeadShape.None && set.Helm != 0 ? set.Helm
                    : piece is ArmouryPiece.Legs or ArmouryPiece.Feet or ArmouryPiece.Hands && set.Lower != 0 ? set.Lower
                    : set.Primary;
                Add($"{set.Prefix} {noun}", piece, baseEntity, mask, armour, 0, colour, set.Secondary, set.Trim, level, words, set.Name, material, head: head);
            }
            Piece(set.Torso, ArmouryPiece.Torso, torso, 0x2, robe ? set.Armour + Part(0.7) : set.Armour);
            if (legs != 0) Piece(plate ? "Greaves" : "Leggings", ArmouryPiece.Legs, legs, 0x8, Part(0.7));
            Piece(plate ? "Sabatons" : "Boots", ArmouryPiece.Feet, feet, 0x10, Part(0.35));
            Piece(plate || set.Style == 'R' ? "Gauntlets" : "Gloves", ArmouryPiece.Hands, hands, 0x20, Part(0.35));
            Piece(HeadNoun(set.Head), ArmouryPiece.Head, HeadgearBase, 0x1, Part(0.55), set.Head);
            Piece(plate ? "Pauldrons" : set.Style is 'L' ? "Spaulders" : set.Style == 'R' ? "Shoulder Guards" : "Mantle", ArmouryPiece.Shoulders, HeadgearBase, 0x4, Part(0.45));
        }
        foreach (var set in Sets) AddSet(set, "");
        // Then (after the fifty, so every earlier piece keeps its template id) each Heavy Plate and Royal Knight set forged in each of the five
        // metals, in that metal's own colour all over: helm, shoulders, gauntlets and boots included, nothing of the set's first colours left.
        foreach (var set in Sets.Take(HeavySets))
            foreach (var metal in SetMetals)
                AddSet(set with
                {
                    Name = $"{metal.Name} {set.Name}", Prefix = $"{metal.Name} {set.Prefix}",
                    Primary = metal.Primary, Secondary = metal.Secondary, Trim = metal.Trim, Helm = 0, Lower = 0,
                    Armour = Math.Max(6, set.Armour - 6 + metal.Bonus),
                    Words = $"{set.Words} This one is forged wholly of {metal.Name.ToLowerInvariant()}, in the metal's own colour.",
                }, metal.Name);

        // Then (after the metals, so every earlier piece keeps its template id) the same sets in each alloy (1.0.4).
        foreach (var set in Sets.Take(HeavySets))
            foreach (var alloy in SetAlloys)
                AddSet(set with
                {
                    Name = $"{alloy.Name} {set.Name}", Prefix = $"{alloy.Name} {set.Prefix}",
                    Primary = alloy.Primary, Secondary = alloy.Secondary, Trim = alloy.Trim, Helm = 0, Lower = 0,
                    Armour = Math.Max(6, set.Armour - 6 + alloy.Bonus),
                    Words = $"{set.Words} This one is forged wholly of {alloy.Words}.",
                }, alloy.Name);

        // (0.4.92 drew the starter kit's cloth hat here, as a last catalog piece. Taken out again in 0.4.93, your "if the 2002 version had no hats, dont add the
        // feature then": the 2002 game has no hat model for the kit's hat, which is an earring item under that name (StartingKitGameplay), so it is not drawn.)

        var heads = all.Where(i => i.Head != HeadShape.None).ToList();
        for (var h = 0; h < heads.Count; h++)
        {
            heads[h].HeadIndex = h;
            foreach (var body in heads[h].Bodies) Slots[(h, body)] = (uint)Slots.Count;
        }
        All = all; Headgear = heads;
        SetNames = all.Where(i => i.Set.Length > 0).Select(i => i.Set).Distinct().ToArray();
        foreach (var item in all) ByName[item.Name] = item;
    }

    private static string HeadNoun(HeadShape shape) => shape switch
    {
        HeadShape.Coif => "Coif", HeadShape.Hood => "Hood", HeadShape.Hat => "Hat", HeadShape.GreatHelm => "Great Helm",
        HeadShape.Sallet => "Sallet", HeadShape.Armet => "Visored Helm", HeadShape.CrownedHelm => "Crowned Helm",
        HeadShape.Crested => "Crested Helm", HeadShape.Winged => "Winged Helm", HeadShape.Horned => "Horned Helm", _ => "Helm",
    };

    public static string Describe(ArmouryElement element) => element switch
    {
        ArmouryElement.Fire => "fire", ArmouryElement.Acid => "acid", ArmouryElement.Lightning => "lightning",
        ArmouryElement.Frost => "frost", ArmouryElement.Poison => "poison", _ => "",
    };

    /// <summary>The catalog entry an item's name is (a treasure grade or a craft's word before it allowed: "Fine Iron Coif").</summary>
    public static ArmouryItem? Find(string name)
    {
        for (var at = 0; at >= 0 && at < name.Length; at = name.IndexOf(' ', at) is var space and >= 0 ? space + 1 : -1)
            if (ByName.TryGetValue(name[at..], out var item)) return item;
        return null;
    }

    public static ArmouryItem? ByTemplate(uint template) =>
        template >= FirstTemplate && template - FirstTemplate < (uint)All.Count ? All[(int)(template - FirstTemplate)] : null;

    /// <summary>A headpiece's worn look on a body (0: none for that body).</summary>
    public static uint AppearanceFor(ArmouryItem item, uint body) =>
        item.HeadIndex >= 0 && Slots.TryGetValue((item.HeadIndex, body), out var slot) ? FirstAppearance + slot : 0;

    public static uint MeshFor(ArmouryItem item, uint body) =>
        item.HeadIndex >= 0 && Slots.TryGetValue((item.HeadIndex, body), out var slot) ? FirstMesh + slot : 0;

    /// <summary>Every (headpiece, body) the Remastery records draw, with its look and mesh.</summary>
    public static IEnumerable<(ArmouryItem Item, uint Body, uint Appearance, uint Mesh)> HeadLooks() =>
        Slots.OrderBy(s => s.Value).Select(s => (Headgear[s.Key.Head], s.Key.Body, FirstAppearance + s.Value, FirstMesh + s.Value));

    /// <summary>Whether a record id is one of the headpieces' (a game without them cannot draw a body wearing one).</summary>
    public static bool IsHeadgearRecord(uint id) =>
        id - FirstAppearance < (uint)Slots.Count || id - FirstMesh < (uint)Slots.Count ||
        id - FirstMaterial < (uint)Headgear.Count || id - FirstModifier < (uint)Headgear.Count ||
        id - FirstTexture < (uint)Headgear.Count || id - FirstSurface < (uint)Headgear.Count;
}
