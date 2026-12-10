// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's treasure (0.4.34; your "fix loot to drop weapons/armor/items of use", "update all loot fully" and "about 4,000
/// loot items"). Every weapon, piece of armour or clothing, shield and piece of jewelry the installed 2002 data can draw (an
/// item definition with a model, an icon and a name; its own records say how it is held or worn) is treasure, in eight grades:
/// the item as found, then Sturdy, Fine, Superior, Exquisite, Masterwork, Heroic and Legendary, each +1 more to weapon damage
/// or armour, the grade in its name (499 items x 8 grades: about 4,000 kinds of loot). A kill may drop one, at a level the creature's own (the item's minimum level, better grades deeper in), and most of
/// the time one the killer can use. The observed loot tables still drop as before; this comes on top.
/// </summary>
internal sealed class TreasureCatalog
{
    public static readonly string[] Grades = ["", "Sturdy", "Fine", "Superior", "Exquisite", "Masterwork", "Heroic", "Legendary"];
    public const int MaximumGrade = 7;

    public List<SavedItem> Weapons { get; } = new();
    public List<SavedItem> Armour { get; } = new();
    public List<SavedItem> Shields { get; } = new();
    public List<SavedItem> Jewelry { get; } = new();
    public int BaseItems => Weapons.Count + Armour.Count + Shields.Count + Jewelry.Count;
    /// <summary>Distinct treasure: each base item in each grade.</summary>
    public int Entries => BaseItems * Grades.Length;

    /// <summary>The name of an item in a grade: the item's own name, with the grade before it above the first.</summary>
    public static string GradedName(string name, int grade) => grade <= 0 ? name : $"{Grades[Math.Min(grade, MaximumGrade)]} {name}";

    internal static TreasureCatalog Load(DatReader portal, Func<uint, SavedItem?> item)
    {
        var catalog = new TreasureCatalog();
        foreach (var did in portal.dids.Where(d => d.id >> 24 == 0x81).Select(d => d.id).Distinct().OrderBy(id => id))
        {
            var entity = 0x47000000 | (did & 0xFFFFFF);
            if (item(entity) is not { } found || !Treasure(found)) continue;
            if (found.Implement != 0) catalog.Weapons.Add(found);
            // Off hand only and not a weapon: a buckler, targe or shield (Kingsland's shield table gives it its armour).
            else if ((found.Mask & 0x80) != 0 && (found.Mask & Apparel.BodySlots) == 0) catalog.Shields.Add(found);
            else if ((found.Mask & Apparel.BodySlots) != 0 && found.Worn is { Count: > 0 }) catalog.Armour.Add(found);
            else if ((found.Mask & (Apparel.AllSlots & ~Apparel.BodySlots & ~Apparel.HandSlots)) != 0) catalog.Jewelry.Add(found);
        }
        return catalog;
    }

    /// <summary>Treasure is what a player would carry: not a crafting material, quest item or developers' test object.</summary>
    private static bool Treasure(SavedItem item) =>
        item.CraftTrait == 0 && item.Quest == 0 && item.Visual != 0 && item.Icon != 0 && item.Name.Length > 1 &&
        !item.Name.Contains("Test", StringComparison.OrdinalIgnoreCase) && !item.Name.Contains("My First", StringComparison.OrdinalIgnoreCase) &&
        !item.Name.Contains("{{", StringComparison.Ordinal) && !item.Name.StartsWith("Dev", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a character's species and body can use the item (its description's species, its worn looks, its mask).</summary>
    public static bool UsableBy(SavedItem item, SavedCharacter who)
    {
        if (item.UsableBy.Length > 0 && !item.UsableBy.Contains(who.Species.ToString(), StringComparer.OrdinalIgnoreCase)) return false;
        if (item.Worn is { Count: > 0 } worn && !worn.ContainsKey(Apparel.Key(who.Species, who.Sex))) return false;
        return item.Requirements.Refusal(who) is not { } why || why.StartsWith("This item requires level", StringComparison.Ordinal);
    }

    /// <summary>
    /// The weights of the eight grades for a creature of a level: from level 1 (mostly as found, Legendary 1 in 500) to level
    /// 50 and above (Fine and Superior most often, Legendary 1 in 50), in between in proportion.
    /// </summary>
    public static double[] GradeWeights(uint level, int boost)
    {
        var deep = Math.Clamp(level / 50.0, 0, 1);
        double[] low = [40, 28, 16, 9, 4, 2, 0.8, 0.2], high = [12, 22, 22, 17, 12, 8, 5, 2];
        var weights = low.Select((w, g) => w + (high[g] - w) * deep).ToArray();
        for (var b = 0; b < boost; b++) { for (var g = MaximumGrade; g > 0; g--) { weights[g] += weights[g - 1] * 0.5; weights[g - 1] *= 0.5; } }
        return weights;
    }

    /// <summary>One treasure for a creature of a level, killed by a character: a template and its grade, or null.</summary>
    public (SavedItem Item, int Grade)? Roll(uint level, SavedCharacter killer, int boost, Random random)
    {
        // A kind first (weapons and armour most often), then an item of it that suits the level and, mostly, the killer.
        var kinds = new (List<SavedItem> Items, int Weight)[] { (Weapons, 42), (Armour, 38), (Shields, 8), (Jewelry, 12) }
            .Where(k => k.Items.Count > 0).ToArray();
        if (kinds.Length == 0) return null;
        var pick = random.Next(kinds.Sum(k => k.Weight));
        var kind = kinds[^1].Items;
        foreach (var k in kinds) { if (pick < k.Weight) { kind = k.Items; break; } pick -= k.Weight; }
        bool Suits(SavedItem item) => item.Requirements.Stats.GetValueOrDefault(700u) <= level + 3;
        var forKiller = kind.Where(i => Suits(i) && UsableBy(i, killer)).ToList();
        var pool = forKiller.Count > 0 && random.NextDouble() < 0.8 ? forKiller : kind.Where(Suits).ToList();
        if (pool.Count == 0) return null;
        var template = pool[random.Next(pool.Count)];
        var weights = GradeWeights(level, boost);
        var roll = random.NextDouble() * weights.Sum();
        var grade = 0;
        for (; grade < MaximumGrade; grade++) { if (roll < weights[grade]) break; roll -= weights[grade]; }
        return (template, grade);
    }
}
