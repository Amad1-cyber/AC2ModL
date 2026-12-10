namespace MODAC2.Server;

/// <summary>
/// Vitae, the death penalty, as chosen for Kingsland on 2026-11-28 (the 2002 game's text says only that vitae is counted
/// in points and comes back as the player earns experience: "As you gain XP, your Vitae will rise. The XP you gain can
/// still be spent in the normal way."). Each death costs <see cref="PerDeath"/> points, down to at most
/// <see cref="MaxPenalty"/> points below full; each point is 1% off maximum health and vigor. A point comes back for every
/// 1% of the current level's experience span earned (the experience from this level to the next), so a death early on is
/// soon made good and a death late on costs more play. Earned experience still counts in full for levels and skills.
/// </summary>
internal static class Vitae
{
    public const uint PerDeath = 5, MaxPenalty = 40;

    /// <summary>A maximum (health or vigor) with the penalty taken off; never below 1.</summary>
    public static uint Cap(uint maximum, uint penalty) =>
        Math.Max(1u, (uint)(maximum * (ulong)(100 - Math.Min(penalty, MaxPenalty)) / 100));

    /// <summary>The penalty after one more death.</summary>
    public static uint AfterDeath(uint penalty) => Math.Min(MaxPenalty, penalty + PerDeath);

    /// <summary>The experience that wins back one point: 1% of the level's experience span, at least 1.</summary>
    public static ulong PointCost(ulong levelSpan) => Math.Max(1, levelSpan / 100);

    /// <summary>
    /// Earned experience applied to the penalty: the new penalty, the experience carried towards the next point, and the
    /// points won back. Experience past a full recovery is not banked.
    /// </summary>
    public static (uint Penalty, ulong Progress, uint Regained) Earn(uint penalty, ulong progress, ulong experience, ulong pointCost)
    {
        if (penalty == 0) return (0, 0, 0);
        pointCost = Math.Max(1, pointCost);
        var total = progress + experience;
        var points = (uint)Math.Min(penalty, total / pointCost);
        var left = penalty - points;
        return (left, left == 0 ? 0 : total - points * pointCost, points);
    }

    /// <summary>"95%": how much vitae a penalty leaves.</summary>
    public static string Percent(uint penalty) => $"{100 - Math.Min(penalty, MaxPenalty)}%";
}
