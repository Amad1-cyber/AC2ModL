// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>The four kinds of retail treasure property Kingsland supports: armour, weapon damage, weapon speed and vigor cost.</summary>
internal enum PropertyFamily { ArmorLevel, Damage, Speed, VigorCost }

/// <summary>
/// A retail magic property one item carries (0.5.3): the 2002 effect it comes from (<c>Eff_Tsys_Item_ArmorLevel_Hardened</c>), its
/// name in the game's own words ("of Hardening"), the Kingsland stat it raises and by how many percent.
/// </summary>
internal sealed record ItemProperty(string Effect, string Title, uint Stat, float Percent);

/// <summary>One of the 2002 treasure system's item properties as the installed data defines it.</summary>
internal sealed record RetailPropertyKind(string Effect, string Title, string Description, PropertyFamily Family, float MinPercent, float MaxPercent)
{
    /// <summary>1 (weakest) to 5 within its family, by the data's own ranges.</summary>
    public int Tier { get; init; }
}

/// <summary>
/// The 2002 treasure system's item properties (0.5.3, your "do Large Content Recovery"), read from the installed portal.dat:
/// the <c>Eff_Tsys_Item_*</c> effect records. Each names itself ("of Durability" ... "of Imperviousness", "of Flesh-Ripping" ...
/// "of Soul-Rending") and holds its range: armour level and weapon damage as a multiplier (Durability 1.01-1.03 up to
/// Imperviousness 1.10-1.12; Fleshripper 1.01-1.03 up to Soulrender 1.12-1.14), weapon speed and vigor cost as a reduction
/// (Balanced 1-2 up to Alacrity 9-10; Plated 1-2 up to Ether 9-10). Kingsland applies each as that many percent on its own
/// armour, damage, speed and vigor-cost rules.
/// <para>
/// Not in the installed data, so Kingsland's own: which tier a treasure grade or a recipe's quality gives (the 2002 treasure
/// tables were the server's), and that an item carries one property. The elemental and draining properties (Fire, Ice, Poison
/// and the like, which act on a struck target) and the jewelry defences are not supported.
/// </para>
/// </summary>
internal sealed class RetailItemProperties
{
    public List<RetailPropertyKind> Kinds { get; } = new();

    public static uint StatOf(PropertyFamily family) => family switch
    {
        PropertyFamily.ArmorLevel => 0x40262,
        PropertyFamily.Damage => 0x40258,
        PropertyFamily.Speed => 0x40259,
        _ => 0x40261,
    };

    /// <summary>The 2002 mutation property (a recipe's BiasProfile key, TsysEnum) a family answers to, if any.</summary>
    public static PropertyFamily? FamilyOfMutation(uint tsysEnum) => tsysEnum switch
    {
        0x40000062 => PropertyFamily.ArmorLevel,
        0x40000064 => PropertyFamily.Damage,
        0x40000066 => PropertyFamily.VigorCost,
        0x40000067 => PropertyFamily.Speed,
        _ => null,
    };

    /// <summary>The families an item can carry: a weapon's damage, speed and vigor cost; a shield's armour and vigor cost; armour's armour.</summary>
    public static PropertyFamily[] FamiliesFor(SavedItem item) =>
        item.Implement != 0 ? [PropertyFamily.Damage, PropertyFamily.Speed, PropertyFamily.VigorCost]
        : (item.Mask & 0x80) != 0 && (item.Mask & Apparel.BodySlots) == 0 ? [PropertyFamily.ArmorLevel, PropertyFamily.VigorCost]
        : (item.Mask & Apparel.BodySlots) != 0 ? [PropertyFamily.ArmorLevel]
        : [];

    /// <summary>Kingsland's tier for a treasure grade: none as found, Sturdy and Fine 1, Superior 2, Exquisite 3, Masterwork 4, Heroic and Legendary 5.</summary>
    public static int TierOfGrade(int grade) => grade switch { <= 0 => 0, 1 or 2 => 1, 3 => 2, 4 => 3, 5 => 4, _ => 5 };

    /// <summary>Kingsland's tier for a 2002 recipe's mutation quality (50 to 501 in the data): 1 to 100 tier 1, up to 401 and above tier 5.</summary>
    public static int TierOfQuality(uint quality) => (int)Math.Clamp((quality + 99) / 100, 1, 5);

    /// <summary>
    /// A property of a family and tier: its magnitude anywhere in the data's range, or (<paramref name="random"/> null, the replays'
    /// steady crafting) the range's least.
    /// </summary>
    public ItemProperty? Roll(PropertyFamily family, int tier, Random? random)
    {
        var kind = Kinds.FirstOrDefault(k => k.Family == family && k.Tier == Math.Clamp(tier, 1, 5));
        if (kind is null) return null;
        var percent = random is null ? kind.MinPercent : kind.MinPercent + (float)random.NextDouble() * (kind.MaxPercent - kind.MinPercent);
        return new ItemProperty(kind.Effect, kind.Title, StatOf(family), MathF.Round(percent, 1));
    }

    internal static RetailItemProperties Load(DatReader portal, Func<StringInfo?, string> resolve)
    {
        var result = new RetailItemProperties();
        using var reader = portal.getFileReader(new DataId(0x56000005));
        var names = new WLib(reader, SectionType.VTable).byteStream.vTable.packageNameToType;
        var found = new List<RetailPropertyKind>();
        foreach (var (name, package) in names.Where(p => p.Key.StartsWith("Eff_Tsys_Item_", StringComparison.Ordinal)))
        {
            PropertyFamily? family = name["Eff_Tsys_Item_".Length..].Split('_')[0] switch
            {
                "ArmorLevel" => PropertyFamily.ArmorLevel, "Damage" => PropertyFamily.Damage,
                "Speed" => PropertyFamily.Speed, "VigorCost" => PropertyFamily.VigorCost, _ => null,
            };
            var did = new DataId(0x70000000u | (uint)package);
            if (family is null || !portal.contains(did) || WState.Read(portal.readFileBytes(did)) is not { Count: > 1 } members ||
                members[0].Fields.Length < 35) continue;
            var words = members[0].Fields;
            float a = BitConverter.UInt32BitsToSingle(words[33]), b = BitConverter.UInt32BitsToSingle(words[34]);
            if (!float.IsFinite(a) || !float.IsFinite(b)) continue;
            // Armour and damage: a multiplier (1.01 to 1.14); speed and vigor cost: a reduction (-1 to -10).
            var multiplier = family is PropertyFamily.ArmorLevel or PropertyFamily.Damage;
            float low = Math.Min(a, b), high = Math.Max(a, b);
            if (multiplier ? low < 1 || high > 1.5f : low < -20 || high >= 0) continue;
            var (minPercent, maxPercent) = multiplier ? ((low - 1) * 100, (high - 1) * 100) : (-high, -low);
            var texts = members.Where(m => m.Text is not null).Select(m => resolve(m.Text)).ToArray();
            var title = texts.FirstOrDefault(t => t.StartsWith("of ", StringComparison.Ordinal)) ?? "";
            if (title.Length == 0) continue;
            found.Add(new RetailPropertyKind(name, title, texts.FirstOrDefault(t => t.EndsWith('.')) ?? "", family.Value,
                MathF.Round(minPercent, 1), MathF.Round(maxPercent, 1)));
        }
        foreach (var group in found.GroupBy(k => k.Family))
        {
            var tier = 0;
            foreach (var kind in group.OrderBy(k => k.MaxPercent).ThenBy(k => k.MinPercent).Take(5))
                result.Kinds.Add(kind with { Tier = ++tier });
        }
        Log.Info($"Item properties: {result.Kinds.Count} retail treasure properties read from the installed data " +
            $"({string.Join("; ", result.Kinds.GroupBy(k => k.Family).Select(g => $"{g.Key} {string.Join(", ", g.Select(k => $"{k.Title} {k.MinPercent:0.#}-{k.MaxPercent:0.#}%"))}"))}).");
        return result;
    }
}
