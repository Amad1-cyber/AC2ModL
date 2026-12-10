// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Prototype hit resolution. The original retail hit formula has not been recovered;
/// this authored curve starts at 75% for equal ratings and clamps to 5-95%.
/// Level/mastery ratings adapt Pyrealium's combat.rs policy; the hit curve itself is an
/// explicit local prototype rule, not a claim about retail behavior.
/// </summary>
internal static class CombatRules
{
    private static double Mastery(SavedCharacter character) =>
        character.Skills.GetValueOrDefault(10u) * 2.4 +
        character.Skills.GetValueOrDefault(9u) * 4.4 +
        character.Skills.GetValueOrDefault(11u) * 6.4;

    private static double PlayerRating(SavedCharacter character, uint skill) => SkillEffect.Modify(character.Effects, 0x800000 | skill,
        Math.Max(1, character.Level) * 8.0 + character.Skills.GetValueOrDefault(skill) * 4.0 +
        Mastery(character) + character.ProfessionMastery * 2.4);
    private static double CreatureRating(WorldActor actor, uint skill) =>
        SkillEffect.Modify(actor.Effects, 0x800000 | skill, Math.Max(1, actor.Level) * 8.0);

    /// <summary>A player's rating against a blow: <see cref="GameMasterRules.DefenceFactor"/> times as high in GM mode.</summary>
    private static double DefenceRating(SavedCharacter character, uint skill) =>
        PlayerRating(character, skill) * (character.GameMaster ? GameMasterRules.DefenceFactor : 1);

    private static double Chance(double attack, double defense)
    {
        var sum = attack + defense;
        return sum <= 0 ? 0.75 : Math.Clamp(0.75 + 0.5 * (attack - defense) / sum, 0.05, 0.95);
    }

    private static bool Roll(double attack, double defense) => Random.Shared.NextDouble() < Chance(attack, defense);

    /// <summary>The chance the examination panel quotes: the same number a swing is rolled against.</summary>
    public static double PlayerHitChance(SavedCharacter attacker, WorldActor target, uint attackSkill = 7, uint defenseSkill = 8) =>
        Chance(PlayerRating(attacker, attackSkill), CreatureRating(target, defenseSkill));

    public static bool PlayerHits(SavedCharacter attacker, WorldActor target, uint attackSkill = 7, uint defenseSkill = 8) =>
        Roll(PlayerRating(attacker, attackSkill), CreatureRating(target, defenseSkill));

    public static bool CreatureHits(WorldActor attacker, SavedCharacter target, uint attackSkill = 7, uint defenseSkill = 8) =>
        Roll(CreatureRating(attacker, attackSkill), DefenceRating(target, defenseSkill));

    /// <summary>The chance a creature's blow lands on the player (for the GM checks): the same number <see cref="CreatureHits"/> rolls.</summary>
    public static double CreatureHitChance(WorldActor attacker, SavedCharacter target, uint attackSkill = 7, uint defenseSkill = 8) =>
        Chance(CreatureRating(attacker, attackSkill), DefenceRating(target, defenseSkill));

    public static bool PlayerHitsPlayer(SavedCharacter attacker, SavedCharacter target, uint attackSkill = 7, uint defenseSkill = 8) =>
        Roll(PlayerRating(attacker, attackSkill), DefenceRating(target, defenseSkill));
}
