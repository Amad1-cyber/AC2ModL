// SPDX-License-Identifier: AGPL-3.0-only
// The body table and VisualDesc layout follow Pyrealium (https://github.com/CrimsonMage/Pyrealium),
// crates/pyrealium/src/appearance.rs, AGPL-3.0-only. See PYREALIUM-LICENSE.txt.
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace MODAC2.Server;

/// <summary>Records for one species and sex. Every record listed exists in the 2002 portal.dat.</summary>
internal sealed record Body(
    uint Visual,
    uint Entity,
    Placement Start,
    (PhysiqueType Physique, uint Aspect)[] Aspects,
    (PhysiqueType Physique, uint Aspect)[] Clothing);

internal static class Appearance
{
    // Humans start outdoors at Arwic: the 2002 cell_1.dat has no human tutorial dungeon.
    private static readonly Placement Arwic = new(0x75B90031, 131.13126f, 13.535009f, 126.6f, 0);
    private static readonly Placement LugianStart = new(0x58740039, 147.74f, 15.13f, 161.75f, 96);
    private static readonly Placement TumerokStart = new(0x03FD0113, -4.16552f, -27.519f, -24.2035f, 236);
    // Legions species (from the Legions portal.dat: CharGenMatrix start areas 0x40000007 Empyrean and 0x40000009 Drudge).
    private static readonly Placement EmpyreanStart = new(0x03D80212, -3.050097f, -68.02316f, 16.527822f, 0);
    private static readonly Placement DrudgeStart = new(0x8EB70014, 50.736412f, 63.467224f, 87.79268f, 0);

    private static readonly Dictionary<(SpeciesType, SexType), Body> Bodies = new()
    {
        { (SpeciesType.Human, SexType.Male), new(0x1F000023, 0x470000CD, Arwic,
            Faces(0x2000000C, 0x2000000D, 0x2000000E), Clothes(0x20000016, 0x20000014, 0x20000019)) },
        { (SpeciesType.Human, SexType.Female), new(0x1F000024, 0x470000CE, Arwic,
            Faces(0x2000000F, 0x20000010, 0x20000011), Clothes(0x20000017, 0x20000013, 0x2000001A)) },
        { (SpeciesType.Lugian, SexType.Male), new(0x1F000025, 0x470000CF, LugianStart,
            Faces(0x20000000, 0x20000001, 0x20000002), Clothes(0x200001F6, 0x200001F7, 0x2000001C)) },
        { (SpeciesType.Lugian, SexType.Female), new(0x1F000079, 0x470000D1, LugianStart,
            Faces(0x20000003, 0x20000004, 0x20000005), Clothes(0x200001F8, 0x200001F9, 0x20000043)) },
        { (SpeciesType.Tumerok, SexType.Male), new(0x1F000026, 0x470000D0, TumerokStart,
            Faces(0x20000006, 0x20000007, 0x20000008), Clothes(0x20000038, 0x20000039, 0)) },
        { (SpeciesType.Tumerok, SexType.Female), new(0x1F00007A, 0x470000D2, TumerokStart,
            [.. Faces(0x20000009, 0x2000000A, 0x2000000B), (PhysiqueType.Special, 0x2000000A)],
            Clothes(0x20000038, 0x20000039, 0)) },
        // Legions species: every id below is read from the Legions portal.dat's CharGenMatrix and the entities' own data ids.
        { (SpeciesType.Empyrean, SexType.Male), new(0x1F00199E, 0x47003784, EmpyreanStart,
            [.. Faces(0x200003F1, 0x20000435, 0x200003F1), (PhysiqueType.EyeColor, 0x20000489)],
            Clothes(0x20000432, 0x20000431, 0x20000430)) },
        { (SpeciesType.Empyrean, SexType.Female), new(0x1F0019A3, 0x470037B2, EmpyreanStart,
            [.. Faces(0x200003F2, 0x20000433, 0x200003F2), (PhysiqueType.EyeColor, 0x20000489)],
            Clothes(0x2000043C, 0x2000043B, 0x2000043D)) },
        { (SpeciesType.Drudge, SexType.Male), new(0x1F001AA5, 0x47003D9B, DrudgeStart,
            [(PhysiqueType.SkinTone, 0x2000040B)], []) },
        { (SpeciesType.Drudge, SexType.Female), new(0x1F001AA5, 0x47003D9B, DrudgeStart,
            [(PhysiqueType.SkinTone, 0x2000040B)], []) },
    };

    /// <summary>The value id each slider writes on its appearance record.</summary>
    private static readonly Dictionary<PhysiqueType, uint> TraitIds = new()
    {
        { PhysiqueType.SkinTone, 0x1 },
        { PhysiqueType.HeadDetail, 0x3 },
        { PhysiqueType.FrillColor, 0xB },
        { PhysiqueType.HeadFrill, 0xC },
        { PhysiqueType.SkinDetail, 0xF },
        { PhysiqueType.Special, 0x41000003 },
        { PhysiqueType.FaceDetail, 0x4100001C },
        { PhysiqueType.EyeColor, 0x4100002E },
    };

    private const uint ClothingColor = 0x2;
    private const uint ClothingWorn = 0x10;

    private static (PhysiqueType, uint)[] Faces(uint skin, uint head, uint detail) =>
    [
        (PhysiqueType.SkinTone, skin),
        (PhysiqueType.FrillColor, head), (PhysiqueType.HeadDetail, head), (PhysiqueType.HeadFrill, head),
        (PhysiqueType.SkinDetail, detail), (PhysiqueType.FaceDetail, detail),
    ];

    private static (PhysiqueType, uint)[] Clothes(uint shirt, uint pants, uint boots)
    {
        var clothes = new List<(PhysiqueType, uint)>
        {
            (PhysiqueType.ShirtClothingColor, shirt), (PhysiqueType.PantsClothingColor, pants)
        };
        if (boots != 0) clothes.Add((PhysiqueType.BootsClothingColor, boots));
        return clothes.ToArray();
    }

    public static Body? Find(SpeciesType species, SexType sex) => Bodies.GetValueOrDefault((species, sex));

    internal static bool IsHollowCrown(SavedItem item) =>
        item.Authored && item.Entity == HollowCrownAsset.BaseEntity && item.Name == HollowCrownAsset.Name;

    /// <summary>VisualDesc with parent, scale and per-record appearance values (pack flags 0x122).</summary>
    /// <summary>The Hollow Crown's records the Remastery copies add (HollowCrownAsset; tools/Remaster/HollowCrown.cs): its six
    /// worn looks, their meshes, and its material, modifier, texture and surface. A game asking for one of them lacks them all.</summary>
    public static bool IsCrownRecord(uint id) =>
        id is >= HollowCrownAsset.FirstAppearance and <= HollowCrownAsset.FirstAppearance + 5 or >= 0x0608C100 and <= 0x0608C105 or
            0x3108C100 or 0x3008C100 or 0x4008C100 or 0x4110C100;

    public static byte[] VisualDesc(SavedCharacter character) => VisualDesc(character, crown: true);

    /// <summary>
    /// Whether anything worn on the head is drawn (1.0.1, your "disable helmets also" and "Hide the crown too": off). A helmet or the Hollow
    /// Crown still counts for armour and its bonus; it is only not drawn, and one drawn before is taken off the body at its next redraw
    /// (ShownLooks). MODAC2_HELMETS=1 draws them again (the armoury's headpieces, any head piece with a worn look, and the Hollow Crown).
    /// </summary>
    // 9 December 2026 (your "fix hats to show hats"): head pieces are drawn again, by default (MODAC2_HELMETS=0 turns it off). In the Legions data a head
    // piece's worn look is a record of the game's own; the Remastery-only looks below (the crown, the armoury's headpieces) are records a stock
    // Legions install does not have, so they stay off unless MODAC2_REMASTERY=1.
    internal static readonly bool HelmetsShown = Environment.GetEnvironmentVariable("MODAC2_HELMETS") != "0";
    internal static readonly bool RemasteryLooks = Environment.GetEnvironmentVariable("MODAC2_REMASTERY") == "1";

    /// <summary>The body as the game draws it; <paramref name="crown"/> false leaves the Hollow Crown's look out (a game without its
    /// records cannot draw the character with it: the selection screen showed a square, 30 November).</summary>
    public static byte[] VisualDesc(SavedCharacter character, bool crown)
    {
        var body = Find(character.Species, character.Sex)
                   ?? throw new InvalidDataException($"No body records for {character.Species} {character.Sex}.");
        float? Slider(PhysiqueType type) => character.Physique.TryGetValue((uint)type, out var v) ? v : null;

        var records = new Dictionary<uint, Dictionary<uint, float>>();
        Dictionary<uint, float> Record(uint id) =>
            records.TryGetValue(id, out var values) ? values : records[id] = new();

        foreach (var (physique, aspect) in body.Aspects)
            if (Slider(physique) is { } value && TraitIds.TryGetValue(physique, out var trait))
                Record(aspect)[trait] = Math.Clamp(value, 0, 1);

        // Worn clothing and armour show as their own appearance record for this body, marked worn, exactly as the starter
        // clothes do (the starter shirt, pants and boots are the starter items' worn records). Starter clothes are not
        // inventory items yet: each is shown unless something worn covers its slot or keeps it free (a robe, the legs).
        var key = Apparel.Key(character.Species, character.Sex);
        var worn = character.Items.Where(item => Apparel.IsBody(item.Equipped) && item.Worn?.ContainsKey(key) == true && (HelmetsShown || item.Equipped != 0x1)).ToList();
        var covered = worn.Aggregate(0u, (mask, item) => mask | item.Equipped | item.Precluded);
        foreach (var (physique, aspect) in body.Clothing)
        {
            if (Slider(physique) is { } colour)
                Record(aspect)[ClothingColor] = Math.Clamp(colour, 0, 1);
            Record(aspect)[ClothingWorn] = (covered & Apparel.StarterSlot(physique)) != 0 ? 0 : 1;
        }
        foreach (var item in worn)
        {
            var look = Record(item.Worn![key]);
            look[ClothingWorn] = 1;
            // The armoury's pieces (0.4.77): their palette's entries nearest the catalog's colours (primary, secondary, trim).
            if (GameServer.WornTint(item, item.Worn[key]) is { } tints)
                foreach (var (tintKey, intensity) in tints) look[tintKey] = intensity;
            // Its own colour, always sent (your "solve all armors to not blend in with the clothing stock clothes colors", 0.4.74).
            // A worn look sent without one took a colour from the body's other clothes: in the real game (30 November) the Hard
            // Leather Greaves were drawn red like the starter pantaloons, the jacket's sleeves like the tunic's. 0 selects the
            // first colour of the piece's own palette ("zero selects the first DAT color, not an absent modifier": Pyrealium, which
            // sends each worn piece's rolled tint this way). The starting kit's cloth clothes keep the colours chosen at creation.
            if (!look.ContainsKey(ClothingColor))
                look[ClothingColor] = GameServer.KitClothColour(item.Entity) is { } physique && Slider(physique) is { } chosen
                    ? Math.Clamp(chosen, 0, 1) : 0;
        }
        // The crown's look is a helmet's: worn on the head only (0.4.72; worn on a finger it showed one too), and only for a game
        // that has its records.
        var crownLook = HollowCrownAsset.AppearanceFor(key);
        var remasteryLooks = new List<uint>();
        if (crown && HelmetsShown && RemasteryLooks && crownLook != 0 && character.Items.Any(item => item.Equipped == 0x1 && IsHollowCrown(item)))
        { Record(crownLook)[ClothingWorn] = 1; remasteryLooks.Add(crownLook); }
        // The armoury's headpieces (0.4.77): their own records in the Remastery copies (tools/Remaster/Headgear.cs), fitted to this
        // body's head, under the same rule as the crown.
        if (crown && HelmetsShown && RemasteryLooks && character.Items.FirstOrDefault(item => item.Equipped == 0x1 && item.Worn is not { Count: > 0 }) is { } headpiece &&
            GameServer.ArmouryOf(headpiece) is { HeadIndex: >= 0 } armoury && MODAC2.WorldCraft.ArmouryCatalog.AppearanceFor(armoury, key) is var headLook and not 0)
        { Record(headLook)[ClothingWorn] = 1; remasteryLooks.Add(headLook); }
        // A look the body was drawn with and no longer wears (taken off, swapped, gone to a death corpse) is sent as not worn, as a
        // covered starter piece is: a record only left out of the description could stay drawn (1.0.0 build 206, your "armors stay on
        // appearance that is not in the inventory"). The Remastery copies' own records only to games that have them.
        foreach (var look in character.ShownLooks.Where(look => !records.ContainsKey(look)).ToList()) Record(look)[ClothingWorn] = 0;
        if (crown) foreach (var look in character.ShownRemasteryLooks.Where(look => !records.ContainsKey(look)).ToList()) Record(look)[ClothingWorn] = 0;
        character.ShownLooks.UnionWith(worn.Select(item => item.Worn![key]));
        character.ShownRemasteryLooks.UnionWith(remasteryLooks);

        var build = Math.Clamp(Slider(PhysiqueType.Build) ?? 1, 0.5f, 1.5f);
        var height = Math.Clamp(Slider(PhysiqueType.Height) ?? 1, 0.5f, 1.5f);

        var buffer = new MemoryStream();
        using var data = new BinaryWriter(buffer);
        data.Write(0x122u);
        data.Write(body.Visual);
        data.Write(build);
        data.Write(build);
        data.Write(height);
        data.Write(0x21u); // part group: whole tree
        data.Write(0x40000002u);
        data.Write(TableHeader(records.Count));
        foreach (var (record, values) in BucketOrder(records))
        {
            data.Write(record);
            data.Write(TableHeader(values.Count));
            foreach (var (trait, value) in BucketOrder(values))
            {
                data.Write(trait);
                data.Write(value);
            }
        }
        data.Flush();
        return buffer.ToArray();
    }

    // Appearance tables use 47 buckets (size index 2); the client needs each bucket's entries together.
    private static uint TableHeader(int count) => 0x02000000u | (uint)count;

    private static IEnumerable<KeyValuePair<uint, T>> BucketOrder<T>(Dictionary<uint, T> table) =>
        table.OrderBy(p => p.Key % 47).ThenBy(p => p.Key);

    /// <summary>
    /// An item's VisualDesc with global appearance values (pack flags 0x102: the visual, then the part group and the tables, as the
    /// body's own 0x122 lays them out without its scale): the armoury's swords' and shields' metal and glow (0.4.77).
    /// </summary>
    internal static byte[] ItemVisualDesc(uint visual, Dictionary<uint, Dictionary<uint, float>> tables)
    {
        var buffer = new MemoryStream();
        using var data = new BinaryWriter(buffer);
        data.Write(0x102u);
        data.Write(visual);
        data.Write(0x21u); // part group: whole tree
        data.Write(0x40000002u);
        data.Write(TableHeader(tables.Count));
        foreach (var (table, values) in BucketOrder(tables))
        {
            data.Write(table);
            data.Write(TableHeader(values.Count));
            foreach (var (key, value) in BucketOrder(values))
            {
                data.Write(key);
                data.Write(value);
            }
        }
        data.Flush();
        return buffer.ToArray();
    }
}
