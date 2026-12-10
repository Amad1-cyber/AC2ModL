// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's power curve (0.4.59, your "set players HP to reduce it to starter level 1 of 10 HP and let it level up HP slowly
/// and vigor about 25 ... enemies similar", "reduce damage for players and enemies to this system of low damage health to high
/// health and high damage" and "damage counter ... starting at -0.01 to about +20,000 depending on the character stats and
/// weapons/magic").
/// <para>
/// Health and damage are the game's own (its level table, the captures' creature health and damage, weapons, skills, armour,
/// critical hits, magic) times <see cref="Power"/> of the level they belong to: a tenth at level 1, 3.62% more each level, 20
/// times at level 150. A level 1 character has 10 health and strikes for about 1.00; level 10: 51 health; level 50: 570; level
/// 150: 80,000, its best blows (weapon, skills, magic, a critical) near 20,000. A creature's health and blows follow the same
/// curve at its own level, so a fight at even levels takes as many blows as it always did; a stronger level counts for more.
/// </para>
/// <para>
/// Blows are whole points (0.4.60, your "change the decimals back to normal numbers instead"): the blow on the curve to the
/// nearest point and never less than 1, the same number the combat log tells, floated over the one hit and taken off its
/// health. Heals follow the curve in whole points; regeneration keeps what it leaves of a point for its next tick. Vigor is a
/// quarter of the game's own at every level (25 at level 1).
/// </para>
/// </summary>
internal static partial class KingslandScale
{
    public const double FirstLevel = 0.1, PerLevel = 1.0362, VigorDivisor = 4;
    public const uint TopLevel = 150;

    /// <summary>
    /// Whether the curve is on (2 December 2026, your "if the game world and players and creatures did not have the current health system and
    /// vigor system at low points, disable it and re-enable the 2002 version of vitals"): the 2002 game's health and vigor are its own tables
    /// (100 and 100 at level 1, the captures' creatures at their own health and damage), so the curve is OFF unless the host sets
    /// MODAC2_KINGSLAND_SCALE=1. Off, every function here answers in the game's own units (power 1, vigor undivided), and a character saved on
    /// the curve is brought back to them at its next entry (<see cref="Convert"/>). The tests that count on the curve run with it on.
    /// </summary>
    public static bool Enabled => _enabled ??= Environment.GetEnvironmentVariable("MODAC2_KINGSLAND_SCALE") == "1"; // (read at the first use, so a test that sets it first is obeyed)
    private static bool? _enabled;

    /// <summary>Saved characters' vitals: in the game's own units (0: before 0.4.59, and again since 0.4.93) or on Kingsland's curve (1).</summary>
    public const int Version = 1;

    /// <summary>The units new and saved characters are kept in now: 1 with the curve on, else 0 (the game's own).</summary>
    public static int Target => Enabled ? Version : 0;

    /// <summary>The vigor divisor in force: 4 on the curve, else 1.</summary>
    public static double Divisor => Enabled ? VigorDivisor : 1;

    /// <summary>The curve itself, whether it is on or not (a character saved on it is brought back with it).</summary>
    internal static double Curve(uint level) => FirstLevel * Math.Pow(PerLevel, Math.Clamp(level, 1u, TopLevel) - 1);

    /// <summary>The curve: what the game's own health and damage are multiplied by at <paramref name="level"/> (1 when it is off).</summary>
    public static double Power(uint level) => Enabled ? Curve(level) : 1;

    /// <summary>A health amount in the game's own units (a maximum, a heal) at <paramref name="level"/>, in whole points: 100 at
    /// level 1 is 10; any amount stays at least 1.</summary>
    public static uint Health(uint amount, uint level) =>
        amount == 0 ? 0 : (uint)Math.Clamp(Math.Round(amount * Power(level), MidpointRounding.AwayFromZero), 1, uint.MaxValue);

    /// <summary>A vigor amount in the game's own units: a quarter (100 → 25); any amount stays at least 1.</summary>
    public static uint Vigor(uint amount) => amount == 0 ? 0 : (uint)Math.Max(1, Math.Round(amount / Divisor, MidpointRounding.AwayFromZero));

    /// <summary>A blow worked out in the game's own units (after armour) by someone of <paramref name="level"/>, on the curve
    /// (to the hundredth inside, at least 0.01; <see cref="Whole"/> is the number it counts for).</summary>
    public static double Damage(double amount, uint level) => amount <= 0 ? 0 : Math.Max(0.01, Math.Round(amount * Power(level), 2, MidpointRounding.AwayFromZero));

    /// <summary>A blow in whole points: to the nearest point and never less than 1 (0 only for none at all).</summary>
    public static uint Whole(double amount) =>
        amount <= 0 ? 0 : (uint)Math.Clamp(Math.Round(amount, MidpointRounding.AwayFromZero), 1, uint.MaxValue);

    /// <summary>The whole points a blow of <paramref name="amount"/> takes from <paramref name="health"/>: all of it, or all
    /// that is left.</summary>
    public static uint Points(uint health, double amount) => Math.Min(health, Whole(amount));

    /// <summary>Regeneration in the game's own units at <paramref name="level"/> as whole points, the fraction kept for the next tick.</summary>
    public static uint Regain(ref double carried, double amount, uint level) => Carry(ref carried, amount * Power(level));

    /// <summary>Vigor's regeneration in the game's own units as whole points, the fraction kept for the next tick.</summary>
    public static uint RegainVigor(ref double carried, double amount) => Carry(ref carried, amount / Divisor);

    private static uint Carry(ref double carried, double amount)
    {
        carried += Math.Max(0, amount);
        var whole = Math.Floor(carried + 1e-9);
        carried -= whole;
        return (uint)whole;
    }

    /// <summary>A blow as the combat log tells it, in whole points: "7", "1,204".</summary>
    public static string Shown(double amount) => Whole(amount).ToString("#,0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The number floated over the one hit (your "floating number damage should show ... reduce damage or heal damage"): the
    /// blow's whole points, the same as the combat log's; heals float the whole points gained.
    /// </summary>
    public static int Floating(double amount) => (int)Math.Min(int.MaxValue, Whole(amount));

    /// <summary>A creature's or person's vigor, shown on its target panel: a player's of its level, in Kingsland's units.</summary>
    public static uint ActorVigor(uint level) => Vigor(PlayerProgression.ForNumber(Math.Max(1, level)).Vigor);
}
