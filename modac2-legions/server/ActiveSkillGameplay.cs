// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private static (uint Attack, uint Defense) CombatRatings(uint mode) => mode == 0x41000011 ? (1u, 2u) :
        mode is 0x41000010 or 0x41000015 ? (12u, 13u) : (7u, 8u);

    private static uint EffectDamage(IEnumerable<ActiveEffect> effects, uint damage) =>
        (uint)Math.Max(1, Math.Round(damage * SkillEffect.DamageFactor(effects)));

    /// <summary>Seconds between a character's blows: its main-hand weapon's pace (Weapons, 0.4.60), quicker or slower with
    /// attack-speed effects.</summary>
    private float AttackInterval(SavedCharacter character) =>
        (float)(CraftWeaponSeconds(MainHand(character)) / Math.Clamp(SkillEffect.Modify(character.Effects, 0x30129, 1), 0.1, 5)
                / (1 + CraftGearBonus(character, 0x40263) / 100)
                * CharacterAttributes.PaceFactor(character.Attributes) // Speed (0.4.69)
                * SkillEffect.Factor(character.Effects, SkillEffect.WeaponSpeed)); // Leaden Weapon (build 172)

    private static double CraftWeaponSeconds(SavedItem? weapon) => Weapons.Seconds(weapon) / (1 + (weapon?.ItemBonus(0x40259) ?? 0) / 100);

    private static double CraftGearBonus(SavedCharacter who, uint stat) =>
        Math.Min(60, who.Items.Where(i => i.Equipped != 0).Sum(i => i.ItemBonus(stat)));

    private static double CraftWeaponDamage(SavedItem? weapon) => 1 + (weapon?.ItemBonus(0x40258) ?? 0) / 100;

    /// <summary>
    /// A weapon blow as it lands (0.4.60): from <paramref name="standard"/> (the character's standard blow in the game's own units,
    /// after armour), the weapon's average blow on Kingsland's curve at the striker's level, and this blow a whole number of points
    /// anywhere in its range (Weapons, 0.4.66: an average of 3 is 2-4). A Game Master's every attack does
    /// <see cref="GameMasterRules.Blow"/> (your "GM should do 500 damage each attack").
    /// </summary>
    private static double WeaponBlow(SavedCharacter character, double standard, SavedItem? weapon) =>
        character.GameMaster ? GameMasterRules.Blow
            // Strength, Coordination or Intellect for the weapon's way of fighting (CharacterAttributes, 0.4.69).
            : Weapons.Roll(weapon, standard * CharacterAttributes.BlowFactor(character.Attributes, weapon?.CombatMode ?? 0), character.Level)
                * CraftWeaponDamage(weapon);

    /// <summary>The weapon in the main hand, or null.</summary>
    internal static SavedItem? MainHand(SavedCharacter character) => character.Items.FirstOrDefault(i => i.Equipped == 0x40);

    private bool HandleEffectsCommand(Connection client, string text)
    {
        if (!text.Trim().Equals("@effects", StringComparison.OrdinalIgnoreCase)) return false;
        var effects = client.Effects.Where(e => e.EndsAt > Elapsed).ToArray();
        client.Send(Script2002.Chat(effects.Length == 0 ? "You have no active effects." : "Active effects: " +
            string.Join(", ", effects.Select(e => $"{e.Source} ({Math.Ceiling(e.EndsAt - Elapsed)}s)")) + ".", 8));
        return true;
    }
    // Skills' effects (Ease Suffering's heal among them: skill 0x55 in the 2002 data, healing 25 at rank 1 from its own
    // record) are applied from the installed data in SkillEffectsGameplay.cs. Until 0.4.22 an authored heal was hooked to
    // skill 0x37, which in the 2002 data is Oubliette, so it never ran.

    private static double SkillCooldownRemaining(SavedCharacter character, uint skillId) =>
        character.SkillCooldowns.TryGetValue(skillId, out var readyAt)
            ? Math.Max(0, (readyAt - DateTimeOffset.UtcNow).TotalSeconds)
            : 0;

    private void StartSkillCooldown(SavedCharacter character, SkillDefinition skill)
    {
        // Sooner under the Warder of Cragstone's blessing (CragstoneExcavation.cs); the skill window shows the shorter wait.
        character.SkillCooldowns[skill.Id] = DateTimeOffset.UtcNow.AddSeconds(skill.Reset * RechargeFactor(character));
        if (_clients.Values.FirstOrDefault(c => c.Playing == character) is { } client) SendSkillInfo(client, skill.Id);
    }
}
