// SPDX-License-Identifier: AGPL-3.0-only
// The worn-appearance table and the species-sex key follow AC2RE (Clothing.wornAppearanceDidHash, PhysiqueSpeciesSexId);
// the record layout is the 2002 one, read from the installed portal.dat. Showing worn clothing as appearance records on
// the body follows Pyrealium's appearance.rs (AGPL-3.0-only).
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Clothing, armour and jewelry. The slots are the game's InvLoc bits (enum record 0x23000074): 0x1 head, 0x2 chest,
/// 0x4 back, 0x8 legs, 0x10 feet, 0x20 hands, 0x40 main hand, 0x80 off hand, 0x100 and 0x200 rings, 0x400 neck.
/// An item's own data says where it may go (stat 275, ValidInventoryLocations), what it keeps free (283,
/// PrecludedInventoryLocations: a robe the legs) and, for clothing and armour, how it looks on each body: its weenie state
/// (record 0x71 plus the entity's low 24 bits) holds the Clothing package's worn-appearance table, keyed by species and sex.
/// A body the table does not name cannot wear the item: the 2002 data has, for example, Tumerok moccasins and Human boots.
/// The 2002 game does not dress the character itself when an equip is acknowledged (its EquipItem_Done builds the worn
/// entry without a visual), so the server shows worn clothing as appearance records on the body, as it already shows the
/// starter clothes, and sends the body again when that changes.
/// </summary>
internal static class Apparel
{
    public const uint HandSlots = 0xC0, BodySlots = 0x3F, AllSlots = 0x7FF;
    public const uint ShirtSlot = 0x2, PantsSlot = 0x8, BootsSlot = 0x10;

    /// <summary>One of the eleven slot bits.</summary>
    public static bool IsSlot(uint slot) => slot != 0 && (slot & (slot - 1)) == 0 && (slot & AllSlots) == slot;
    public static bool IsHand(uint slot) => (slot & HandSlots) != 0;
    /// <summary>A slot whose item shows on the body (head to hands), as opposed to the hands and the jewelry slots.</summary>
    public static bool IsBody(uint slot) => (slot & BodySlots) != 0;

    public static string SlotName(uint slot) => slot switch
    {
        0x1 => "head", 0x2 => "chest", 0x4 => "back", 0x8 => "legs", 0x10 => "feet", 0x20 => "hands",
        0x40 => "main hand", 0x80 => "off hand", 0x100 or 0x200 => "finger", 0x400 => "neck", _ => $"slot 0x{slot:X}"
    };

    /// <summary>AC2's PhysiqueSpeciesSexId for a body: the sex (0x1000 male, 0x2000 female) and the species (1 Human,
    /// 2 Lugian, 4 Tumerok).</summary>
    public static uint Key(SpeciesType species, SexType sex) => (uint)sex | (uint)species;

    // The species bits: 1 Human, 2 Lugian, 4 Tumerok and, in the Legions data, 8 Drudge and 16 Empyrean (the Legions pieces are keyed by them).
    private static bool IsKey(uint key) => (key & ~0x301Fu) == 0 && (key & 0x3000) is 0x1000 or 0x2000 && (key & 0x1F) is 1 or 2 or 4 or 8 or 16;

    private static string Plural(uint species) => species switch { 1 => "Humans", 2 => "Lugians", 4 => "Tumeroks", 8 => "Drudges", 16 => "Empyreans", _ => "others" };

    /// <summary>Who a worn table dresses, for the refusal: "Tumeroks", "Humans and Lugians".</summary>
    public static string Wearers(IReadOnlyDictionary<uint, uint> worn)
    {
        var names = worn.Keys.Select(key => key & 0x1F).Distinct().OrderBy(species => species).Select(Plural).ToList();
        return names.Count switch { 0 => "nobody", 1 => names[0], _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] };
    }

    /// <summary>
    /// The worn-appearance table of a 2002 weenie state record, or null when the record is not one or not laid out as
    /// expected. The record is <c>[id][size][count][count member ids]</c>, then the members: a reference (flag 0x20000000)
    /// is one more word; any other is <c>[0][native type u16][package u16]</c>, the native payload, then
    /// <c>[n][n words][n tags]</c> aligned to 4. The payloads read here are the AAHash (type 1, <c>[header][pairs]</c>) and the
    /// AppliedAppearanceKey (type 0x10, a key and a float), the only natives a clothing record holds; any other stops the
    /// read rather than guessing its size. The table is the AAHash whose keys are all species-sex ids and whose values are
    /// all appearance records (0x20xxxxxx).
    /// </summary>
    public static Dictionary<uint, uint>? ReadWornTable(byte[] record, uint expectedId)
    {
        try
        {
            using var data = new BinaryReader(new MemoryStream(record));
            if (data.ReadUInt32() != expectedId) return null;
            data.ReadUInt32();
            var count = data.ReadUInt32();
            if (count is 0 or > 64) return null;
            for (var i = 0; i < count; i++) data.ReadUInt32();
            Dictionary<uint, uint>? table = null;
            for (var member = 0; member < count; member++)
            {
                var flags = data.ReadUInt32();
                if ((flags & 0x20000000) != 0) { data.ReadUInt32(); continue; }
                if (data.ReadUInt32() != 0) return null;
                var native = data.ReadUInt16(); data.ReadUInt16();
                if (native == 1)
                {
                    var entries = data.ReadUInt32() & 0xFFFFFF;
                    if (entries > 64) return null;
                    var hash = new Dictionary<uint, uint>();
                    for (var i = 0; i < entries; i++) hash[data.ReadUInt32()] = data.ReadUInt32();
                    if (hash.Count > 0 && hash.All(pair => IsKey(pair.Key) && pair.Value >> 24 == 0x20)) table ??= hash;
                }
                else if (native == 0x10) { data.ReadUInt32(); data.ReadSingle(); }
                else if (native != 0) return null;
                var length = data.ReadUInt32();
                if (length > 512) return null;
                data.ReadBytes((int)length * 4 + (int)length);
                while (data.BaseStream.Position % 4 != 0) data.ReadByte();
            }
            // The Legions records end with one more word, the package's own type (AC2RE WState.packageType); the 2002 ones end at the last member.
            var rest = record.Length - data.BaseStream.Position;
            return rest is 0 or 4 ? table : null;
        }
        catch (EndOfStreamException) { return null; }
    }

    /// <summary>
    /// The slot a double-click wears an item in: the first slot the item may go in that is free, else the slot it prefers
    /// (whatever is there is swapped into the pack), else the first it may go in. 0 for an item worn only in the hands.
    /// </summary>
    /// <param name="mask">Where the item may go (stat 275).</param>
    /// <param name="preferred">The slot it prefers (stat 282).</param>
    /// <param name="taken">The slots already worn.</param>
    public static uint DefaultSlot(uint mask, uint preferred, uint taken)
    {
        var valid = mask & AllSlots & ~HandSlots;
        if (valid == 0) return 0;
        for (uint bit = 1; bit <= 0x400; bit <<= 1)
            if ((valid & bit) != 0 && (taken & bit) == 0) return bit;
        if (IsSlot(preferred) && (valid & preferred) != 0) return preferred;
        for (uint bit = 1; bit <= 0x400; bit <<= 1)
            if ((valid & bit) != 0) return bit;
        return 0;
    }

    /// <summary>The body slot each starter-clothes record covers.</summary>
    public static uint StarterSlot(PhysiqueType physique) => physique switch
    {
        PhysiqueType.ShirtClothingColor => ShirtSlot, PhysiqueType.PantsClothingColor => PantsSlot,
        PhysiqueType.BootsClothingColor => BootsSlot, _ => 0
    };
}
