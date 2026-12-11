// SPDX-License-Identifier: AGPL-3.0-only
// Wire layouts follow Pyrealium combat_visual.rs and AC2RE; keys are checked against installed animation tables.
using AC2RE.Definitions;
namespace MODAC2.Server;

internal sealed class AnimationCatalog
{
    private readonly Dictionary<uint, HashSet<(uint Mode, uint Behavior)>> _visuals = new();
    public static AnimationCatalog Load(DatReader portal, IEnumerable<uint> visuals)
    {
        var catalog = new AnimationCatalog();
        var tables = new Dictionary<uint, HashSet<(uint, uint)>>();
        HashSet<(uint, uint)> Read(uint visual, HashSet<uint> visiting)
        {
            if (catalog._visuals.TryGetValue(visual, out var known)) return known;
            if (visual == 0 || !visiting.Add(visual) || !portal.contains(new DataId(visual))) return [];
            var result = new HashSet<(uint, uint)>();
            try
            {
                using var reader = portal.getFileReader(new DataId(visual));
                var desc = new VisualDesc(reader);
                result.UnionWith(Read(desc.parentDid.id, visiting));
                if (desc.behaviorTableDid.id != 0 && portal.contains(desc.behaviorTableDid))
                {
                    if (!tables.TryGetValue(desc.behaviorTableDid.id, out var combos))
                    {
                        using var tr = portal.getFileReader(desc.behaviorTableDid);
                        combos = new BehaviorTable(tr).comboLookup.Where(p => p.Value.animKey != 0)
                            .Select(p => (p.Key.modeId, p.Key.behaviorId)).ToHashSet();
                        tables[desc.behaviorTableDid.id] = combos;
                    }
                    result.UnionWith(combos);
                }
            }
            catch (Exception) { /* An unsupported descriptor supplies no animations. */ }
            catalog._visuals[visual] = result;
            return result;
        }
        foreach (var visual in visuals.Distinct()) Read(visual, []);
        return catalog;
    }
    public bool Supports(uint visual, uint mode, uint behavior) =>
        _visuals.TryGetValue(visual, out var keys) && keys.Contains((mode, behavior));

    /// <summary>Whether the model has any motion in this mode (a creature's fighting stance).</summary>
    public bool HasMode(uint visual, uint mode) => _visuals.TryGetValue(visual, out var keys) && keys.Any(k => k.Mode == mode);
}

internal sealed partial class GameServer
{
    private const uint PeaceMode = 0x40000001, MonsterMode = 0x41000012, DeadMode = 0x41000005, DeathBehavior = 0x4100001F;
    /// <summary>The least reach of a player's attack: a creature's melee reach and half a metre for the lag of position reports.</summary>
    internal const float PlayerReach = CreatureRoles.MeleeReach + 0.5f;
    private static uint WeaponMode(SavedCharacter c)
    {
        var weapon = c.Items.FirstOrDefault(i => i.Equipped == 0x40);
        if (weapon is { ShieldCombatMode: > 0 } && c.Items.Any(i => i.Equipped == 0x80 &&
            ((i.Implement & (uint)ImplementType.Shield) != 0 || i.Implement == 0 && ArmourRule.IsShield(i.Name))))
            return weapon.ShieldCombatMode;
        if (OffhandWeapon(c) is not null && weapon?.Implement is > 0 &&
            weapon.CombatMode is not (0x41000010 or 0x41000011 or 0x41000015)) return 0x4100000E;
        return weapon?.CombatMode is > 0 ? weapon.CombatMode : weapon?.Implement switch
        {
            4 or 0x8000 => 0x41000010, 0x1000 => 0x41000015,
            8 or 0x40000 or 0x200000 => 0x41000011, 2 => 0x4100000A, _ => 0x4100000F
        };
    }
    private static uint BasicBehavior(uint mode) => mode switch
    { 0x41000010 or 0x41000015 => 0x410000E2, 0x41000011 => 0x410000B0, _ => 0x41000089 };
    private void BroadcastPlayer(Connection owner, INetMessage message)
    {
        foreach (var viewer in _clients.Values.Where(c => c == owner || c.Visible.Contains(owner.Playing!.Id))) viewer.Send(message);
    }

    /// <summary>The result the damage hook names (Pyrealium's capture of the retail server: paired with a health change).</summary>
    private const uint HealthResult = 0x40000008;

    /// <summary>
    /// The number the 2002 game floats over someone hit or healed (your "damage counter points"): a story on the one hit
    /// (<c>Physics__DoStory</c> 0x100A8, a PhysicsStory with flags 2: the attacker) with one hook (StoryHookData) of type 1,
    /// damage, naming the one hit (0x100), the result (0x80) and the signed change of health (0x800; negative for damage,
    /// positive for healing). Read from the 2002 game's own readers: PhysicsStory 0x61A5D0 (flags; 2 an instance id, 4
    /// behaviour, 8 and 0x10 a word each), its hook list 0x61A3A0 (a count, then the hooks), StoryHookData 0x619B00 (flags with
    /// the type in the low four bits; 0x100 an instance id, 0x20 another, 0x80, 0x200, 0x400, 0x800, 0x1000 a word each). The
    /// game draws it with its own damage-text option; the health itself still goes in its own update.
    /// </summary>
    internal static RawMessage DamageStory(ulong victim, ushort instance, ushort stamp, ulong attacker, int change, uint result = HealthResult) =>
        new(0x100A8, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(victim); w.Write(instance); w.Write(stamp);
            w.Write(2u); w.Write(attacker != 0 ? attacker : victim);
            w.Write(1u);
            w.Write(0x981u); w.Write(victim); w.Write(result); w.Write(change);
        }));

    /// <summary>A creature's damage (or healing) number, for everyone who sees it; it takes the creature's next visual number.</summary>
    private void ShowCreatureDamage(WorldActor actor, ulong attacker, int change)
    {
        if (change == 0) return;
        Broadcast(actor, DamageStory(actor.Id, actor.Instance, ++actor.VisualStamp, attacker, change));
    }

    /// <summary>A player's damage (or healing) number, for them and everyone who sees them; it takes their next visual number.</summary>
    private void ShowPlayerDamage(Connection victim, ulong attacker, int change)
    {
        if (change == 0 || victim.Playing is not { } character || !victim.SceneReady) return;
        BroadcastPlayer(victim, DamageStory(character.Id, character.Instance, ++victim.BehaviorStamp, attacker, change));
    }

    /// <summary>
    /// The character's body again (<c>Physics__UpdateVisualDesc</c> 0x1009F: the object, its lifetime stamp, the next
    /// visual stamp, then the VisualDesc), to its owner and everyone who can see it, after worn clothing changed. The layout
    /// is AC2RE's UpdateVisualDescMsg and Pyrealium's appearance update; the VisualDesc is the one the character list and
    /// the world entry already send, which the 2002 game draws.
    /// </summary>
    private void SendBodyAppearance(Connection client)
    {
        var character = client.Playing!;
        var stamp = ++client.BehaviorStamp;
        RawMessage Update(bool crown) => new(0x1009F, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(character.Id); w.Write(character.Instance); w.Write(stamp);
            w.Write(Appearance.VisualDesc(character, crown));
        }));
        // The crown's look only to games that have its records (Crownless).
        RawMessage? withCrown = null, without = null;
        foreach (var viewer in _clients.Values.Where(c => c == client || c.Visible.Contains(character.Id)))
            viewer.Send(Crownless(viewer) ? without ??= Update(false) : withCrown ??= Update(true));
    }
    private void SetPlayerMode(Connection client, uint mode)
    {
        client.CombatMode = mode;
        BroadcastPlayer(client, Mode(client.Playing!, ++client.BehaviorStamp, mode));
    }
    private static RawMessage Behavior(ulong id, ushort instance, ushort stamp, uint behavior, uint mode = 0, ulong target = 0, bool locked = false) =>
        new(0x1007F, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(id); w.Write(instance); w.Write(stamp);
            w.Write(1u | (mode != 0 ? 2u : 0u) | (target != 0 ? 0x2000u : 0u) | (locked ? 0x800u : 0u));
            w.Write(behavior);
            if (mode != 0) w.Write(mode);
            if (target != 0) w.Write(target);
            if (locked) w.Write(1u);
        }));
    private static RawMessage AttackStory(SavedCharacter c, ushort stamp, uint behavior, ulong target, uint skill) =>
        new(0x100A8, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(c.Id); w.Write(c.Instance); w.Write(stamp);
            w.Write(skill == 0 ? 0x26u : 0x16u); w.Write(c.Id);
            w.Write(0x2601u); w.Write(behavior); w.Write(target); w.Write(1u); w.Write(0u);
            if (skill != 0) w.Write(skill);
            w.Write(0u);
        }));
    /// <summary>The weapon a story names for a player's attack: the main hand's, else the off hand's; 0 for none.</summary>
    private static ulong MainWeaponId(SavedCharacter c) =>
        (c.Items.FirstOrDefault(i => i.Equipped == 0x40) ?? c.Items.FirstOrDefault(i => i.Equipped == 0x80))?.Id ?? 0;

    /// <summary>The combat results a story names (AC2RE CombatResultType; the 2002 game compares the same numbers). Evade is a
    /// blow turned aside by a block or a parry.</summary>
    internal const uint MissResult = 0x40000007, HitResult = 0x40000008, CriticalResult = 0x40000009, EvadeResult = 0x4000000B;

    /// <summary>The 2002 data's generic melee auto-attack (Com_Me_AutoAttack): every creature's blow is told as it (0.4.52).</summary>
    private const uint CreatureMeleeSkill = 0x6;

    /// <summary>
    /// A spell's story (0.4.51, your "magic does not show its FX"): the caster's motion toward the target and the spell's skill, as
    /// <see cref="AttackStory"/> sends them, followed by one hook for each of the skill's attack hooks the way the retail server
    /// builds them (AC2RE WorldObject.doAttack): a projectile hook first creates its missile (hook type 2) and fires it at the
    /// target (type 3, naming the attack hook), a damaging one is a damage hook (type 1) and any other a plain one (type 0), each
    /// with the target and the result. The 2002 game reads the same hook layout (StoryHookData 0x619B00: the type in the low four
    /// bits, then the target 0x100, the weapon 0x20, the result 0x80, the attack hook number 0x400) and plays the effects the skill's
    /// own attack hooks name for that result: the casting glow on the caster, the bolt, the hit, critical or miss effect on the
    /// target. Before 0.4.51 the stories had no hooks, so a spell showed its casting motion and nothing else. The damage hook carries
    /// no health change: the number still comes from the target's own story (<see cref="DamageStory"/>), so it is never drawn twice.
    /// </summary>
    internal static RawMessage SpellStory(ulong attacker, ushort instance, ushort stamp, uint behavior, ulong target, SkillDefinition skill,
        uint result, ulong weapon = 0, int healthChange = 0) =>
        new(0x100A8, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(attacker); w.Write(instance); w.Write(stamp);
            w.Write(0x16u); w.Write(attacker);
            w.Write(0x2601u); w.Write(behavior); w.Write(target); w.Write(1u); w.Write(0u);
            w.Write(skill.Id);
            WriteHooks(w, skill, target, result, weapon, healthChange, withMotion: true);
        }));

    /// <summary>
    /// A blow's result with no motion of its own (0.4.52): a story from the attacker (flags 0x12: the attacker and the skill, no
    /// behaviour) carrying the skill's hooks, sent with a creature's swing, whose motion keeps its own behaviour message as before.
    /// The game plays the effects the hooks name for the result on the one struck: the hit sparks and flinch, the critical flinch,
    /// or the evade of a blow that missed or was blocked or parried.
    /// </summary>
    internal static RawMessage HookStory(ulong attacker, ushort instance, ushort stamp, ulong target, SkillDefinition skill, uint result, int healthChange = 0) =>
        new(0x100A8, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(attacker); w.Write(instance); w.Write(stamp);
            w.Write(0x12u); w.Write(attacker);
            w.Write(skill.Id);
            WriteHooks(w, skill, target, result, 0, healthChange);
        }));

    /// <summary>The hooks of a skill's story, one for each of its attack hooks, in the retail server's order (see <see cref="SpellStory"/>).</summary>
    /// <remarks>
    /// The first damage hook carries the blow's health change (StoryHookData's TARGET_HEALTH, 0x800: <c>m_targetHealthChange</c>)
    /// when there is one (0.4.67, your "the damage is doing more than indicated in the chat box"): without it the game wrote
    /// "hits you with Melee Auto Attack for 0 points of damage" (and "You hit X with Unpredictable Blow for 0 points") over every
    /// blow that took health. The hook's number is the one the game floats and tells, as the blow lands; that blow sends no
    /// separate damage story (<see cref="CarriesHealth"/>), so the number is drawn once.
    /// </remarks>
    private static void WriteHooks(AC2Writer w, SkillDefinition skill, ulong target, uint result, ulong weapon, int healthChange = 0, bool withMotion = false)
    {
        // In a story that carries the caster's motion (withMotion: SpellStory), the missile's flight and the damage name the motion
        // hook they fire on (ANIM_HOOK_NUMBER 0x200, read by the Legions client's StoryHookData as AC2RE has it, 0x646C70 in 7160:
        // target 0x100, weapon 0x20, result 0x80, then 0x200, 0x400, 0x800), as AC2RE's doAttack sends them. A creature's HookStory
        // has no motion to wait for and keeps playing at once; the 2002 data's hooks have none, so its stories are unchanged.
        var hooks = new List<(uint Type, bool Target, bool Weapon, bool Result, uint Anim, uint Number, int Health)>();
        var told = healthChange == 0;
        for (var i = 0; i < skill.AttackHooks.Count; i++)
        {
            var hook = skill.AttackHooks[i];
            if (!withMotion) hook = hook with { AnimHook = 0 };
            if (hook.Projectile) { hooks.Add((2, false, false, false, 0, 0, 0)); hooks.Add((3, true, weapon != 0, false, hook.AnimHook, (uint)i, 0)); }
            var health = hook.Damaging && !told ? healthChange : 0;
            if (health != 0) told = true;
            hooks.Add((hook.Damaging ? 1u : 0u, true, hook.Damaging && weapon != 0, true, hook.Damaging ? hook.AnimHook : 0, (uint)i, health));
        }
        w.Write((uint)hooks.Count);
        foreach (var (type, hasTarget, hasWeapon, hasResult, anim, number, health) in hooks)
        {
            w.Write(type | (hasTarget ? 0x100u : 0) | (hasWeapon ? 0x20u : 0) | (hasResult ? 0x80u : 0) | (anim != 0 ? 0x200u : 0) |
                (number != 0 ? 0x400u : 0) | (health != 0 ? 0x800u : 0));
            if (hasTarget) w.Write(target);
            if (hasWeapon) w.Write(weapon);
            if (hasResult) w.Write(result);
            if (anim != 0) w.Write(anim);
            if (number != 0) w.Write(number);
            if (health != 0) w.Write(health);
        }
    }

    /// <summary>Whether a skill's story can carry a blow's health change (it has a damage hook): then no separate damage story is sent.</summary>
    internal static bool CarriesHealth(SkillDefinition? skill) => skill is not null && skill.AttackHooks.Any(h => h.Damaging);

    /// <summary>
    /// The skill a basic attack in magic mode is (0.4.51): the species' own magic auto-attack of the installed data, the three in
    /// turn (Hum_Ma_AutoAttackMissile1-3 0x41-0x43, Lug_Ma_AutoAttackMissile1-3 0xFD-0xFF, Tum_Ma_AutoAttackMissile1-3
    /// 0x26B-0x26D: Magic_Auto1-3, a casting glow, a bolt that flies to the target and its hit effect), else the plain
    /// auto-attacks (0x3E, 0xFA, 0x268 and on).
    /// </summary>
    private SkillDefinition? MagicAutoAttack(SavedCharacter character, int turn)
    {
        uint missile = character.Species switch { SpeciesType.Human => 0x41, SpeciesType.Lugian => 0xFD, _ => 0x26B };
        uint plain = character.Species switch { SpeciesType.Human => 0x3E, SpeciesType.Lugian => 0xFA, _ => 0x268 };
        var visual = Appearance.Find(character.Species, character.Sex)?.Visual ?? 0;
        turn %= 3;
        foreach (var id in new[] { missile + (uint)turn, plain + (uint)turn, missile, plain })
            if (_world!.Population.Skills.TryGetValue(id, out var skill) && skill.AttackHooks.Count > 0 && skill.IsSpell &&
                _world.Population.Animations.Supports(visual, 0x41000011, skill.Behavior))
                return skill;
        return null;
    }

    /// <summary>
    /// The skill any other basic attack is (0.4.52): the species' own melee or missile auto-attack of the installed data, the five
    /// in turn (Hum/Lug/Tum_Me_AutoAttack1-5 0x7A, 0x134, 0x2B0 and on: hit sparks, flinch, critical flinch and evade on the one
    /// struck; Hum/Lug/Tum_Mi_AutoAttackMissile1-5 0xC7, 0x18F, 0x2ED and on: the arrow, the boulder or the Tumerok's missile,
    /// flown to the target). A motion the body cannot play in this mode is passed over.
    /// </summary>
    private SkillDefinition? WeaponAutoAttack(SavedCharacter character, uint mode, int turn)
    {
        var missile = mode is 0x41000010 or 0x41000015;
        uint first = character.Species switch
        {
            SpeciesType.Human => missile ? 0xC7u : 0x7Au,
            SpeciesType.Lugian => missile ? 0x18Fu : 0x134u,
            _ => missile ? 0x2EDu : 0x2B0u
        };
        var visual = Appearance.Find(character.Species, character.Sex)?.Visual ?? 0;
        for (var i = 0; i < 5; i++)
        {
            var id = first + (uint)((turn + i) % 5);
            if (_world!.Population.Skills.TryGetValue(id, out var skill) && skill.AttackHooks.Count > 0 && skill.Behavior != 0 &&
                _world.Population.Animations.Supports(visual, mode, skill.Behavior))
                return skill;
        }
        return null;
    }

    /// <summary>
    /// The skill whose hooks a player's attack story carries, if any (<see cref="SpellStory"/>): any skill with attack hooks (a
    /// spell, a weapon special, a bow skill), or, for a basic attack, the species' own auto-attack for the weapon's mode (magic:
    /// <see cref="MagicAutoAttack"/>; melee and missile since 0.4.52: <see cref="WeaponAutoAttack"/>). A basic attack's auto-attack
    /// also names the motion, and the next basic attack takes the next one.
    /// </summary>
    private SkillDefinition? StoryFor(Connection client, SavedCharacter character, uint skill, uint mode, ref uint behavior)
    {
        if (skill == 0)
        {
            var auto = mode == 0x41000011 ? MagicAutoAttack(character, client.AutoTurn) : WeaponAutoAttack(character, mode, client.AutoTurn);
            if (auto is null) return null;
            behavior = auto.Behavior; client.AutoTurn = (client.AutoTurn + 1) % 60;
            return auto;
        }
        return _world?.Population.Skills.TryGetValue(skill, out var definition) == true && definition.AttackHooks.Count > 0 ? definition : null;
    }

    /// <summary>The result a spell's story names for a roll.</summary>
    private static uint SpellResult(bool hits, bool critical) => !hits ? MissResult : critical ? CriticalResult : HitResult;

    /// <summary>
    /// A caster's spell (0.4.48, your "fix spells to show an effect of 3d animation"): its casting motion where its model
    /// has one, and a story from it to its target naming the spell's skill. Since 0.4.51 the story carries the skill's attack
    /// hooks with the cast's result (<see cref="SpellStory"/>), so the game draws the spell's own effects on the creature and
    /// on the player it hits.
    /// </summary>
    /// <returns>Whether the blow's health change went with the spell's story (then no separate damage story is to be sent).</returns>
    private bool CreatureCast(WorldActor actor, ulong target, uint skill, uint result = HitResult, int healthChange = 0)
    {
        var animation = _world!.Population.Animations;
        uint[] motions = [0x410000B0, 0x41000077, 0x41000089];
        var behavior = motions.FirstOrDefault(b => animation.Supports(actor.Visual, MonsterMode, b));
        if (behavior == 0) return false;
        if (actor.Mode != MonsterMode)
        {
            actor.Mode = MonsterMode;
            Broadcast(actor, new RawMessage(0x10082, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
            { w.Write(actor.Id); w.Write(actor.Instance); w.Write(++actor.VisualStamp); w.Write(actor.Mode); })));
        }
        if (skill != 0 && _world.Population.Skills.TryGetValue(skill, out var spell) && spell.AttackHooks.Count > 0)
        {
            var carried = healthChange != 0 && CarriesHealth(spell);
            Broadcast(actor, SpellStory(actor.Id, actor.Instance, ++actor.VisualStamp, behavior, target, spell, result, 0, carried ? healthChange : 0));
            return carried;
        }
        Broadcast(actor, new RawMessage(0x100A8, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(actor.Id); w.Write(actor.Instance); w.Write(++actor.VisualStamp);
            w.Write(skill == 0 ? 0x26u : 0x16u); w.Write(actor.Id);
            w.Write(0x2601u); w.Write(behavior); w.Write(target); w.Write(1u); w.Write(0u);
            if (skill != 0) w.Write(skill);
            w.Write(0u);
        })));
        return false;
    }

    /// <summary>
    /// A creature's melee blow: its swing (its own behaviour message, as the real game has shown since 0.4.27), then since 0.4.52
    /// the blow's result as a story of the generic melee auto-attack (<see cref="HookStory"/>), so the game draws on the one struck
    /// the 2002 data's own hit sparks and flinch, the critical flinch, or the evade of a blow that missed or was blocked or parried.
    /// </summary>
    /// <returns>Whether the blow's health change went with the story (then no separate damage story is to be sent).</returns>
    private bool CreatureSwing(WorldActor actor, ulong target, uint result = HitResult, int healthChange = 0)
    {
        var animation = _world!.Population.Animations;
        var behavior = animation.Supports(actor.Visual, MonsterMode, 0x41000077) ? 0x41000077u : 0x41000089u;
        if (!animation.Supports(actor.Visual, MonsterMode, behavior)) return false;
        if (actor.Mode != MonsterMode)
        {
            actor.Mode = MonsterMode;
            Broadcast(actor, new RawMessage(0x10082, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
            { w.Write(actor.Id); w.Write(actor.Instance); w.Write(++actor.VisualStamp); w.Write(actor.Mode); })));
        }
        Broadcast(actor, Behavior(actor.Id, actor.Instance, ++actor.VisualStamp, behavior, target: target));
        if (_world.Population.Skills.TryGetValue(CreatureMeleeSkill, out var melee) && melee.AttackHooks.Count > 0)
        {
            var carried = healthChange != 0 && CarriesHealth(melee);
            Broadcast(actor, HookStory(actor.Id, actor.Instance, ++actor.VisualStamp, target, melee, result, carried ? healthChange : 0));
            return carried;
        }
        return false;
    }
    private void PlayerDied(Connection client)
    {
        StopMusic(client);
        client.Attacking = false; client.CombatMode = DeadMode;
        BroadcastPlayer(client, Behavior(client.Playing!.Id, client.Playing.Instance, ++client.BehaviorStamp, DeathBehavior, DeadMode, locked: true));
        client.Send(Script2002.Call(0x8204001B, Script2002.Build(w => Script2002.Integer(w, 0))));
    }
    private void PlayerRevived(Connection client)
    {
        var c = client.Playing!;
        BroadcastPlayer(client, new RawMessage(0x10080, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        { w.Write(c.Id); w.Write(c.Instance); w.Write(++client.BehaviorStamp); w.Write(DeathBehavior); })));
        client.CombatMode = PeaceMode;
        BroadcastPlayer(client, new RawMessage(0x100A9, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        { w.Write(c.Id); w.Write(c.Instance); w.Write(++client.BehaviorStamp); w.Write(PeaceMode); })));
    }
}
