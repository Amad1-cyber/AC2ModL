namespace MODAC2.Server;

/// <summary>
/// Critical hits, as chosen for Kingsland on 2026-11-28 (the 2002 data has no base rule; it only describes three skills
/// as having "increased bonuses to critical strikes": End Game 0xA9, Critical Shot 0xCD and Critical Throw 0x311). Every
/// hit, by a player or a creature, has a <see cref="BaseChance"/> chance to be critical; a skill whose own description
/// mentions critical strikes has <see cref="SkillChance"/>. A critical hit does <see cref="Multiplier"/> times the damage.
/// </summary>
internal static class CriticalHits
{
    public const double BaseChance = 0.05, SkillChance = 0.15, Multiplier = 1.5;

    /// <summary>Whether a skill's description says it has bonuses to critical strikes.</summary>
    public static bool MentionsCriticalStrikes(string description) =>
        description.Contains("critical strike", StringComparison.OrdinalIgnoreCase);

    public static double ChanceFor(bool criticalSkill) => criticalSkill ? SkillChance : BaseChance;

    public static bool Roll(double chance, Random random) => random.NextDouble() < chance;

    /// <summary>The damage of a critical hit: 1.5 times, rounded half up, and always at least one more than a normal hit.</summary>
    public static uint Damage(uint damage) =>
        Math.Max(damage + 1, (uint)Math.Round(damage * Multiplier, MidpointRounding.AwayFromZero));
}
