namespace MODAC2.Server;

/// <summary>
/// Blocks, parries and counters (0.4.47, the 1.0.00 list's "reactive blocks/parries/counters"), Kingsland's own rule: the
/// 2002 data has the shields and weapons but no defence formula. A creature's melee blow that would land can be turned aside:
/// a shield carried in the off hand blocks it (<see cref="BlockBase"/> plus <see cref="BlockPerArmour"/> per point of the
/// shield's armour, at most <see cref="BlockCap"/>); otherwise a melee weapon in the main hand parries it
/// (<see cref="ParryChance"/>), and <see cref="CounterChance"/> of parries become a counter that strikes back for half a blow.
/// Spells from afar (CreatureRoles) cannot be blocked or parried.
/// </summary>
internal static class DefenceRules
{
    public const double BlockBase = 0.10, BlockPerArmour = 0.01, BlockCap = 0.25, ParryChance = 0.08, CounterChance = 0.30;

    public static double BlockChance(int shieldArmour) => shieldArmour <= 0 ? 0 : Math.Min(BlockCap, BlockBase + shieldArmour * BlockPerArmour);

    /// <summary>A melee weapon's mode: not a bow or crossbow (0x41000010), a thrown weapon (0x41000015) or a caster's (0x41000011).</summary>
    public static bool IsMelee(uint mode) => mode is not (0x41000010 or 0x41000011 or 0x41000015 or 0x40000001 or 0x4100000F);
}

internal sealed partial class GameServer
{
    /// <summary>Test hook (development aid): forces every eligible defence to succeed (true), fail (false) or roll (null).</summary>
    private bool? _forcedDefence;

    /// <summary>How a defender meets a creature's landed melee blow (<see cref="RollDefence"/>).</summary>
    private enum Defence { None, Block, Parry, Counter }

    /// <summary>
    /// Whether the defender turns aside a creature's landed melee blow, decided before the blow is shown (0.4.52: the blow's story
    /// tells the game the result, so a turned blow plays the defender's evade instead of a flinch).
    /// </summary>
    private Defence RollDefence(SavedCharacter character)
    {
        bool Rolls(double chance) => _forcedDefence ?? Random.Shared.NextDouble() < chance;
        var shield = character.Items.FirstOrDefault(i => i.Equipped == 0x80 && Armour.ShieldOf(i.Name) is not null);
        if (shield is not null && Rolls(DefenceRules.BlockChance(ShieldValue(shield)!.Value))) return Defence.Block;
        var weapon = character.Items.FirstOrDefault(i => i.Equipped == 0x40);
        if (weapon is null || !DefenceRules.IsMelee(WeaponMode(character)) || !Rolls(DefenceRules.ParryChance)) return Defence.None;
        return Rolls(DefenceRules.CounterChance) ? Defence.Counter : Defence.Parry;
    }

    /// <summary>
    /// The defender turns aside a creature's landed melee blow: the line to tell, or null when the blow lands. A counter
    /// strikes the creature back at once (and may defeat it).
    /// </summary>
    private string? DefendAgainst(Connection client, SavedCharacter character, WorldActor actor) =>
        Defended(client, character, actor, RollDefence(character));

    /// <summary>What a rolled defence does and the line that tells it (null for none).</summary>
    private string? Defended(Connection client, SavedCharacter character, WorldActor actor, Defence defence)
    {
        if (defence == Defence.None) return null;
        if (defence == Defence.Block)
        {
            var shield = character.Items.First(i => i.Equipped == 0x80 && Armour.ShieldOf(i.Name) is not null);
            var damage = shield.CraftBonus(0x40258);
            if (damage == 0) return $"You block {actor.Name}'s blow with your {shield.Name}.";
            var bash = KingslandScale.Points(actor.Health, KingslandScale.Damage(damage, character.Level));
            actor.Health -= bash; RecordDamage(actor, character, bash);
            ShowCreatureDamage(actor, character.Id, -KingslandScale.Floating(bash));
            SendCreatureHealth(actor);
            if (actor.Health == 0) DefeatCreature(client, character, actor);
            return $"You block {actor.Name}'s blow with your {shield.Name} and bash for {KingslandScale.Shown(bash)} damage.";
        }
        var weapon = character.Items.First(i => i.Equipped == 0x40);
        if (defence == Defence.Parry) return $"You parry {actor.Name}'s blow with your {weapon.Name}.";
        // Half a blow, on Kingsland's curve at the defender's level, in whole points (KingslandScale).
        var dealt = WeaponBlow(character, Math.Max(1, EffectDamage(character.Effects, BalancedPlayerDamage((uint)(8 + character.Level * 2) + CraftWeaponBonus(character))) / 2), weapon);
        var counter = KingslandScale.Points(actor.Health, dealt);
        actor.Health -= counter; RecordDamage(actor, character, counter);
        ShowCreatureDamage(actor, character.Id, -KingslandScale.Floating(counter));
        if (counter > 0) SendCreatureHealth(actor);
        if (actor.Health == 0) { DefeatCreature(client, character, actor); return $"You parry {actor.Name}'s blow and counter, striking it down for {KingslandScale.Shown(counter)} damage."; }
        return $"You parry {actor.Name}'s blow and counter, hitting it for {KingslandScale.Shown(counter)} damage.";
    }
}
