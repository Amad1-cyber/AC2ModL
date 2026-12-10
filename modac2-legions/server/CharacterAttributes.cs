// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Kingsland's attributes (0.4.69, your "add attributes to all players, starting creations, new players and old players ...
/// Strength, Intellect, Wisdom, Coordination, Endurance, Speed, Will and Focus, that have meaning to work with the players
/// character, all players start with 1 of each attribute", "each level 5 attribute points are distributed randomly to what
/// attribute is dominant or lesser dominant" and "assessable in the Examine player screen"). Every character has all eight,
/// each 1 at the start; each level gained gives 5 points, each to an attribute drawn at random in proportion to what it already
/// has, so a character grows into its dominant attributes while the lesser ones still rise now and then. A character made before
/// is given the points of every level it has already gained. What each does, a point above the first:
/// <list type="bullet">
/// <item>Strength: melee blows 0.4% harder; Coordination: missile blows; Intellect: magic blows (each at most 60% harder).</item>
/// <item>Endurance: half a point more maximum health; Will: half a point more maximum vigor (Kingsland's units).</item>
/// <item>Speed: blows 0.2% quicker (at most a quarter); Focus: 0.1% more chance of a critical hit (at most 10%).</item>
/// <item>Wisdom: 0.2% more experience (at most a quarter).</item>
/// </list>
/// With MODAC2_CLASSIC_START=1 (the replays) no points are given, so every attribute stays 1 and changes nothing.
/// </summary>
internal static class CharacterAttributes
{
    /// <summary>
    /// Whether attributes exist at all (2 December 2026, your "if the 2002 version did not have attributes, disable the attributes from the
    /// system"): the 2002 game has none (its data and text name no Strength, Intellect or Endurance; a character is its skills, health and
    /// vigor), so they are OFF unless the host sets MODAC2_ATTRIBUTES=1. Off, no points are given, every effect below is neutral, the Examine
    /// panel shows no line and <c>@attributes</c> says there are none. Points a character was given before stay in its save, unused.
    /// </summary>
    public static bool Enabled => _enabled ??= Environment.GetEnvironmentVariable("MODAC2_ATTRIBUTES") == "1"; // (read at the first use, so a test that sets it first is obeyed)
    private static bool? _enabled;

    public static readonly string[] Names = ["Strength", "Intellect", "Wisdom", "Coordination", "Endurance", "Speed", "Will", "Focus"];
    public const int PointsPerLevel = 5;

    /// <summary>What each attribute does, for @attributes and the Examine panel.</summary>
    public static readonly IReadOnlyDictionary<string, string> Meaning = new Dictionary<string, string>
    {
        ["Strength"] = "melee blows +0.4% a point",
        ["Intellect"] = "magic blows +0.4% a point",
        ["Wisdom"] = "experience +0.2% a point",
        ["Coordination"] = "missile blows +0.4% a point",
        ["Endurance"] = "maximum health +0.5 a point",
        ["Speed"] = "blows 0.2% quicker a point",
        ["Will"] = "maximum vigor +0.5 a point",
        ["Focus"] = "critical hits +0.1% a point",
    };

    public static uint Of(IReadOnlyDictionary<string, uint>? attributes, string name) =>
        attributes is not null && attributes.TryGetValue(name, out var value) && value > 0 ? value : 1;

    private static double Above(IReadOnlyDictionary<string, uint>? attributes, string name) => Enabled ? Of(attributes, name) - 1.0 : 0;

    /// <summary>
    /// Every attribute at least 1, then <see cref="PointsPerLevel"/> points for each level after <paramref name="givenUpTo"/> up to
    /// <paramref name="level"/>, each to an attribute drawn in proportion to its value (the dominant ones the likelier). Returns
    /// the attributes raised, one entry per point, in order.
    /// </summary>
    public static List<string> Grant(Dictionary<string, uint> attributes, ref uint givenUpTo, uint level, Random dice)
    {
        if (!Enabled) return [];
        foreach (var name in Names) if (!attributes.TryGetValue(name, out var value) || value < 1) attributes[name] = 1;
        var raised = new List<string>();
        if (givenUpTo < 1) givenUpTo = 1;
        while (givenUpTo < level)
        {
            givenUpTo++;
            for (var point = 0; point < PointsPerLevel; point++)
            {
                var total = Names.Sum(n => (long)attributes[n]);
                var draw = dice.NextInt64(total);
                foreach (var name in Names)
                {
                    draw -= attributes[name];
                    if (draw >= 0) continue;
                    attributes[name]++; raised.Add(name);
                    break;
                }
            }
        }
        return raised;
    }

    /// <summary>A blow's share for the weapon's way of fighting (missile: Coordination, magic: Intellect, else Strength).</summary>
    public static double BlowFactor(IReadOnlyDictionary<string, uint>? attributes, uint combatMode) => 1 + Math.Min(0.6, 0.004 * Above(attributes,
        combatMode switch { 0x41000011 => "Intellect", 0x41000010 or 0x41000015 => "Coordination", _ => "Strength" }));

    public static int HealthBonus(IReadOnlyDictionary<string, uint>? attributes) => (int)(Above(attributes, "Endurance") / 2);
    public static int VigorBonus(IReadOnlyDictionary<string, uint>? attributes) => (int)(Above(attributes, "Will") / 2);
    /// <summary>The share of a blow's seconds left with Speed (1: none taken off, at least 0.75).</summary>
    public static double PaceFactor(IReadOnlyDictionary<string, uint>? attributes) => 1 - Math.Min(0.25, 0.002 * Above(attributes, "Speed"));
    public static double CriticalBonus(IReadOnlyDictionary<string, uint>? attributes) => Math.Min(0.10, 0.001 * Above(attributes, "Focus"));
    /// <summary>Wisdom's experience, in percent (whole), at most 25.</summary>
    public static int ExperiencePercent(IReadOnlyDictionary<string, uint>? attributes) => (int)Math.Min(25, 0.2 * Above(attributes, "Wisdom"));

    public static string Line(IReadOnlyDictionary<string, uint>? attributes) => string.Join(", ", Names.Select(n => $"{n} {Of(attributes, n)}"));
}
