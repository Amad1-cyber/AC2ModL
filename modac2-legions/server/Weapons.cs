// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// What a weapon does in the hand (0.4.60, your "fix server load weapon speed" and "fix damage with weapons, examine weapons
/// to show the damage range"). The game has weapon speed and damage stats (IntStat 601 Weapon_Speed, 600 Weapon_Damage, float
/// 1000 Weapon_Variance), but the 2002 data sets them on none of its 417 weapons: they lived on Turbine's servers, and until
/// 0.4.60 every blow was the same, with a weapon or without, every 1.5 seconds. Kingsland gives each kind of weapon (its
/// implement, IntStat 4000) its pace and its average blow, as a share of the character's standard blow (8 + 2 a level, the
/// weapon's craft and treasure bonus, the live world's balance). Over time a quick weapon and a slow one do the same; bare hands
/// do half.
/// <para>
/// Every blow is a whole number of points anywhere in the weapon's range (0.4.66, your "weapons must damage range like 2-4 damage
/// per hit and so on not 2 to 2"): the average blow on Kingsland's curve, a third of it either way and at least a point, so an
/// average of 3 is 2-4, of 6 is 4-8 and of 30 is 20-40. Before, a blow was the average give or take a sixth, worked out to the
/// hundredth: at the low levels' two or three points that came out the same number every time.
/// </para>
/// </summary>
internal static partial class Weapons
{
    /// <summary>A kind of weapon: seconds between blows, and its average blow as a share of a standard blow.</summary>
    internal readonly record struct Kind(string Name, double Seconds, double Average);

    /// <summary>The pace every weapon had before 0.4.60 (a standard blow every 1.5 seconds).</summary>
    public const double Standard = 1.5;

    public static readonly Kind BareHands = new("bare hands", Standard, 0.50);
    public static readonly Kind Quick = new("quick", 1.0, 0.675);          // dagger, bladefist
    public static readonly Kind OneHanded = new("one-handed", 1.25, 0.835); // sword, club, axe
    public static readonly Kind TwoHanded = new("two-handed", 1.75, 1.165); // bladestaff, battle scythe
    public static readonly Kind Steady = new("steady", Standard, 1.0);      // bows, javelins, cestas, thrown, magic

    /// <summary>Every kind, bare hands first.</summary>
    public static readonly Kind[] Kinds = [BareHands, Quick, OneHanded, TwoHanded, Steady];

    /// <summary>The kind of a weapon by its implement word (0: bare hands).</summary>
    public static Kind Of(uint implement) => implement switch
    {
        0 => BareHands,
        var i when (i & (64 | 512)) != 0 => Quick,
        var i when (i & (2 | 32)) != 0 => OneHanded,
        var i when (i & (1024 | 524288)) != 0 => TwoHanded,
        _ => Steady,
    };

    /// <summary>A kind's average blow in points (to the hundredth): <paramref name="standard"/> (the striker's standard blow in the
    /// game's own units, after armour) times its share, on Kingsland's curve at the striker's level.</summary>
    public static double Average(Kind kind, double standard, uint level) => KingslandScale.Damage(standard * kind.Average, level);

    /// <summary>The whole points a blow of this average does at least and at most: a third of the average either way, at least
    /// one point either way, and never under 1.</summary>
    public static (uint Low, uint High) Range(double average)
    {
        if (average <= 0) return (0, 0);
        var spread = Math.Max(1, average / 3);
        var low = KingslandScale.Whole(Math.Max(1, average - spread));
        return (low, Math.Max(low, KingslandScale.Whole(average + spread)));
    }

    /// <summary>A kind's range at a level for a standard blow.</summary>
    public static (uint Low, uint High) Range(Kind kind, double standard, uint level) => Range(Average(kind, standard, level));

    /// <summary>One blow: a whole number of points anywhere in the range of this average, each as likely.</summary>
    public static uint Roll(double average)
    {
        var (low, high) = Range(average);
        return (uint)Random.Shared.NextInt64(low, (long)high + 1);
    }

    /// <summary>The least and the most any kind (bare hands too) does with this standard blow at this level.</summary>
    public static (uint Low, uint High) Envelope(double standard, uint level) =>
        (Kinds.Min(k => Range(k, standard, level).Low), Kinds.Max(k => Range(k, standard, level).High));
}
