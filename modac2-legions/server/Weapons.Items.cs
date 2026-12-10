// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>A weapon item's kind, pace and blow (Weapons.cs).</summary>
internal static partial class Weapons
{
    public static Kind Of(SavedItem? weapon) => Of(weapon?.Implement ?? 0);

    /// <summary>Seconds between blows with this weapon in the main hand (none: bare hands).</summary>
    public static double Seconds(SavedItem? weapon) => Of(weapon).Seconds;

    /// <summary>A blow with this weapon (none: bare hands): whole points anywhere in its range at the striker's level; a weapon
    /// of its own damage (a starting weapon's 1 to 2, SavedItem.DamageHigh) rolls that at every level.</summary>
    public static uint Roll(SavedItem? weapon, double standard, uint level) =>
        Fixed(weapon) ? (uint)Random.Shared.NextInt64(Math.Min(weapon!.DamageLow, weapon.DamageHigh), (long)weapon.DamageHigh + 1)
                      : Roll(Average(Of(weapon), standard, level));

    /// <summary>This weapon's range at the striker's level, as <see cref="Roll(SavedItem?, double, uint)"/> rolls it.</summary>
    public static (uint Low, uint High) Range(SavedItem? weapon, double standard, uint level) =>
        Fixed(weapon) ? (Math.Min(weapon!.DamageLow, weapon.DamageHigh), weapon.DamageHigh) : Range(Of(weapon), standard, level);

    /// <summary>Whether a weapon has its own damage, the same at every level (a starting weapon).</summary>
    public static bool Fixed(SavedItem? weapon) => weapon is { DamageHigh: > 0 };

    /// <summary>Whether an item is swung (a weapon of any kind; a shield is not).</summary>
    public static bool IsWeapon(SavedItem item) => item.Implement != 0 && (item.Implement & 16) == 0;

    /// <summary>"quick", "fairly quick", "average", "slow" for the examine panel.</summary>
    public static string Pace(SavedItem? weapon) => Seconds(weapon) switch
    {
        <= 1.0 => "quick",
        < Standard => "fairly quick",
        > Standard => "slow",
        _ => "average",
    };
}
