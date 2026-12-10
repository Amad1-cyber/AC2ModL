using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's armour rule. The 2002 items carry no armour values (their quality records have none), so how much a worn piece
/// protects is Kingsland's own, set in <c>content/combat.json</c>: each piece worn on the body (head, chest, back, legs, feet,
/// hands) gives the armour of the first word of the table found in its name ("Plate", "Chain", "Leather"…), else the default;
/// a creature's blow then does <c>damage × 100 / (100 + armour)</c>, rounded down, and never less than 1.
/// </summary>
internal sealed class ArmourRule
{
    public int Default { get; init; } = 3;
    public List<(string Word, int Armour)> ByName { get; init; } =
    [
        ("plate", 14), ("scale", 12), ("chain", 10), ("mail", 10), ("studded", 8), ("bone", 7), ("carapace", 7),
        ("leather", 5), ("hide", 5), ("fur", 4), ("robe", 2), ("cloth", 2), ("tunic", 2), ("shirt", 1), ("pants", 1), ("moccasins", 2)
    ];

    /// <summary>Shields, carried in the off hand: the first word found in the name gives the armour (a shield's own table).</summary>
    public List<(string Word, int Armour)> Shields { get; init; } =
        [("fortress", 12), ("grand", 10), ("tower", 10), ("kite", 8), ("steel", 8), ("stone", 8), ("horned", 7), ("shield", 6), ("targe", 5), ("buckler", 4)];

    /// <summary>The armour a worn body piece with this name gives.</summary>
    public int Of(string itemName)
    {
        foreach (var (word, armour) in ByName)
            if (itemName.Contains(word, StringComparison.OrdinalIgnoreCase)) return armour;
        return Default;
    }

    /// <summary>Whether an item is a shield (its name says shield, buckler or targe), and the armour it gives in the off hand.</summary>
    public int? ShieldOf(string itemName)
    {
        if (!IsShield(itemName)) return null;
        foreach (var (word, armour) in Shields)
            if (itemName.Contains(word, StringComparison.OrdinalIgnoreCase)) return armour;
        return 4;
    }

    public static bool IsShield(string itemName) =>
        itemName.Contains("shield", StringComparison.OrdinalIgnoreCase) || itemName.Contains("buckler", StringComparison.OrdinalIgnoreCase) ||
        itemName.Contains("targe", StringComparison.OrdinalIgnoreCase) || itemName.Contains("aegis", StringComparison.OrdinalIgnoreCase);

    /// <summary>What is left of a blow after armour: rounded down, at least 1 (armour of 0 or less leaves it whole).</summary>
    public static uint Reduce(uint blow, int armour) =>
        armour <= 0 || blow == 0 ? blow : Math.Max(1u, (uint)Math.Floor(blow * 100.0 / (100 + armour)));

    /// <summary>The share of a blow that gets through, in whole percent (for the examine panel).</summary>
    public static int Percent(int armour) => armour <= 0 ? 100 : (int)Math.Round(10000.0 / (100 + armour));

    /// <summary>Reads the "armour" part of combat.json; a part that cannot be read keeps the defaults and says why.</summary>
    public static ArmourRule Parse(string json, out string? problem)
    {
        problem = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("armour", out var armour)) return new ArmourRule();
            var fallback = armour.TryGetProperty("default", out var d) && d.TryGetInt32(out var value) && value is >= 0 and <= 100 ? value : 3;
            string? bad = null;
            List<(string, int)> Table(string name)
            {
                var table = new List<(string, int)>();
                if (armour.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var entry in list.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() != 2 || entry[0].GetString() is not { Length: > 0 } word ||
                            !entry[1].TryGetInt32(out var points) || points is < 0 or > 100)
                        { bad = $"an armour entry is not [\"word\", 0 to 100]: {entry}"; continue; }
                        table.Add((word, points));
                    }
                return table;
            }
            var byName = Table("byName");
            var shields = Table("shields");
            problem = bad;
            var rule = new ArmourRule { Default = fallback };
            return new ArmourRule
            {
                Default = fallback,
                ByName = byName.Count > 0 ? byName : rule.ByName,
                Shields = shields.Count > 0 ? shields : rule.Shields
            };
        }
        catch (JsonException ex) { problem = ex.Message; return new ArmourRule(); }
    }
}

/// <summary>The species an item's own description names ("usable by Humans and Lugians"), the 2002 data's only weapon rule.</summary>
internal static class ItemSpecies
{
    private static readonly string[] Species = ["Human", "Lugian", "Tumerok"];

    /// <summary>The species named after "usable by" (in their singular names), or none when the text does not say.</summary>
    public static string[] UsableBy(string description)
    {
        var at = description.IndexOf("usable by", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return [];
        var rest = description[(at + 9)..];
        var end = rest.IndexOfAny(['.', '\n', ';']);
        if (end >= 0) rest = rest[..end];
        return Species.Where(s => rest.Contains(s, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    /// <summary>"Humans and Lugians", for the messages.</summary>
    public static string Plural(IReadOnlyList<string> species)
    {
        var names = species.Select(s => s + "s").ToList();
        return names.Count switch { 0 => "", 1 => names[0], _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] };
    }
}
