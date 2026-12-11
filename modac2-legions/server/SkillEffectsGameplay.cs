// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// What skills do besides their hit, from the installed 2002 data (see <see cref="SkillEffect"/>): instant heals and damage,
/// damage and healing over time, and stuns. A damaging skill applies its target effects when it hits; a skill that does no
/// weapon damage (ActiveSkill flag 0x200) applies them on its own: a harmful one to the creature it is aimed at, a beneficial
/// one to the player it is aimed at, or the user. Effects on creatures end when they die; on players, at death or logout.
/// </summary>
internal sealed partial class GameServer
{
    private const uint NonDamagingSkill = 0x200, HarmfulSkill = 0x400, SelfTargetedSkill = 0x2000;

    private IEnumerable<SkillEffect> EffectsOf(IEnumerable<uint> records) =>
        records.Select(r => _world!.Population.Effects.GetValueOrDefault(r)).OfType<SkillEffect>();

    private static uint RankOf(SavedCharacter character, SkillDefinition skill) => Math.Max(1, character.Skills.GetValueOrDefault(skill.Id));

    private bool CheckSkillState(Connection client, SavedCharacter character, SkillDefinition skill, ulong target)
    {
        if (ProfessionRefusal(character, skill) is { } professionError) { client.Send(Script2002.Chat(professionError)); return false; }
        if (Elapsed < client.StunnedUntil) { client.Send(Script2002.Chat("You are stunned.")); return false; }
        var targetEffects = _world!.Population.Actors.GetValueOrDefault(target)?.Effects;
        bool Present(uint record) => client.Effects.Any(e => e.Effect.Record == record && e.EndsAt > Elapsed) ||
            targetEffects?.Any(e => e.Effect.Record == record && e.EndsAt > Elapsed && e.Caster == character.Id) == true;
        if (skill.RequiredEffects.Any(record => !Present(record)))
        { client.Send(Script2002.Chat($"{skill.Name} requires its combat opening or preceding effect.")); return false; }
        if (skill.BarringEffects.Any(Present))
        { client.Send(Script2002.Chat($"An active effect prevents {skill.Name}.")); return false; }
        return true;
    }

    private void AddTimedEffect(List<ActiveEffect> effects, ulong caster, float rank, string source, SkillEffect effect)
    {
        effects.RemoveAll(e => e.Effect.Record == effect.Record || effect.Class != 0 && e.Effect.Class == effect.Class &&
            e.Effect.Kind == effect.Kind && e.Effect.Stats.Order().SequenceEqual(effect.Stats.Order()));
        effects.Add(new ActiveEffect { Effect = effect, Source = source, Change = effect.ChangeAt(rank), Rank = rank,
            Magnitude = effect.At(rank), Caster = caster, EndsAt = Elapsed + effect.Duration, NextTick = float.PositiveInfinity });
    }

    private void SyncPlayerMovement(Connection client, SavedCharacter character)
    {
        var velocity = SkillEffect.MovementScale(client.Effects, SkillEffect.Velocity);
        var acceleration = SkillEffect.MovementScale(client.Effects, SkillEffect.Acceleration);
        void Send(uint opcode, float value) => BroadcastPlayer(client, new RawMessage(opcode, AC2RE.Definitions.OrderingType.VISUAL_ORDERED,
            Script2002.Build(w => { w.Write(character.Id); w.Write(character.Instance); w.Write(++client.BehaviorStamp); w.Write(value); })));
        if (client.EffectVelocity != velocity) Send(0x10092, velocity);
        if (client.EffectAcceleration != acceleration) Send(0x10093, acceleration);
        client.EffectVelocity = velocity;
        client.EffectAcceleration = acceleration;
    }

    /// <summary>A skill that does no weapon damage: its effects on their own. False (nothing spent) when there is nothing it can do.</summary>
    private bool UseEffectSkill(Connection client, SavedCharacter character, SkillDefinition skill, ulong target)
    {
        var effects = EffectsOf(skill.TargetEffects).ToList();
        if ((skill.ActiveFlags & HarmfulSkill) != 0)
        {
            if (effects.Count == 0) { client.Send(Script2002.Chat($"{skill.Name} has no effect this server can apply yet.")); return false; }
            if (TouchShard(client, character, target)) return false; // a vault's story shard: its vision (VaultShardGameplay.cs)
            if (_world is null || !_world.Population.Actors.TryGetValue(target, out var actor) || !actor.IsCreature || actor.Health == 0 ||
                !client.Visible.Contains(actor.Id))
            { client.Send(Script2002.Chat($"Select a living enemy for {skill.Name}.")); return false; }
            if (WorldPopulation.Distance(Position(character), actor.At) > Math.Max(3f, skill.Range))
            { client.Send(Script2002.Chat("Your target is out of range.")); return false; }
            var cast = skill.Behavior != 0 ? skill.Behavior : BasicBehavior(WeaponMode(character));
            // A spell's story names its attack hooks, so the game draws its effects on the caster and the creature (0.4.51).
            BroadcastPlayer(client, skill.AttackHooks.Count > 0
                ? SpellStory(character.Id, character.Instance, ++client.BehaviorStamp, cast, actor.Id, skill, HitResult, MainWeaponId(character))
                : AttackStory(character, ++client.BehaviorStamp, cast, actor.Id, skill.Id));
            var harmed = ApplyToCreature(client, character, skill, actor);
            if (skill.AreaRadius > 0)
                foreach (var nearby in AreaCreatures(client, actor, skill.AreaRadius)) harmed += ApplyToCreature(client, character, skill, nearby);
            if (harmed == 0) { client.Send(Script2002.Chat($"{skill.Name} has no effect this server can apply yet.")); return false; }
            return true;
        }
        // Beneficial: the player it is aimed at (in view and in range), else the user.
        var who = client;
        if ((skill.ActiveFlags & SelfTargetedSkill) == 0 && target != character.Id &&
            _clients.Values.FirstOrDefault(c => c.Playing?.Id == target && c.SceneReady) is { Playing: { } other } friend &&
            client.Visible.Contains(other.Id) && WorldPopulation.Distance(Position(character), Position(other)) <= Math.Max(3f, skill.Range))
            who = friend;
        // Aimed at a creature, an item or nobody in reach, a heal its user may take (valid target 1, "self") helps its user, as the
        // game's own heals did with an enemy selected (build 235: Ease Suffering cast mid-fight was refused). A player out of reach
        // is still refused, so a heal meant for a friend is not spent on oneself.
        else if ((skill.ActiveFlags & SelfTargetedSkill) == 0 && target != 0 && target != character.Id &&
                 (_clients.Values.Any(c => c.Playing?.Id == target) || skill.ValidTargets != 0 && (skill.ValidTargets & 1) == 0))
        { client.Send(Script2002.Chat("Select a living ally in range.")); return false; }
        if ((skill.ValidTargets & 0x400) != 0 && who != client && (client.Fellowship is null || client.Fellowship != who.Fellowship))
        { client.Send(Script2002.Chat("This skill requires a fellowship member.")); return false; }
        var recipients = new List<Connection> { who };
        if (skill.AreaRadius > 0 && client.Fellowship is { } fellowship)
            recipients.AddRange(_clients.Values.Where(c => c != who && c.SceneReady && c.Fellowship == fellowship && c.Playing is { Health: > 0 } fellow &&
                WorldPopulation.Distance(Position(who.Playing!), Position(fellow)) <= skill.AreaRadius &&
                (c == client || client.Visible.Contains(fellow.Id))));
        var applied = recipients.Sum(recipient => ApplyToPlayer(client, character, skill, effects, recipient)) +
            ApplyToPlayer(client, character, skill, EffectsOf(skill.UserEffects), client, userEffects: true);
        if (applied == 0) { client.Send(Script2002.Chat($"{skill.Name} has no effect this server can apply yet.")); return false; }
        // A heal or a blessing with attack hooks is a story aimed at the one it helps, so its glow shows on them (0.4.51); a skill
        // without any keeps its motion alone.
        var motion = skill.Behavior != 0 ? skill.Behavior : 0x41000022;
        BroadcastPlayer(client, skill.AttackHooks.Count > 0
            ? SpellStory(character.Id, character.Instance, ++client.BehaviorStamp, motion, who.Playing!.Id, skill, HitResult, MainWeaponId(character))
            : Behavior(character.Id, character.Instance, ++client.BehaviorStamp, motion));
        return true;
    }

    private IEnumerable<WorldActor> AreaCreatures(Connection client, WorldActor primary, float radius) =>
        _world!.Population.Actors.Values.Where(a => a != primary && a.IsCreature && a.Health > 0 && client.Visible.Contains(a.Id) &&
            WorldPopulation.Distance(primary.At, a.At) <= radius &&
            (!DungeonCells.SameDungeon(primary.At.Cell, a.At.Cell) || _world.Population.Dungeons.Sees(primary.At.Cell, a.At.Cell)))
            .OrderBy(a => WorldPopulation.Distance(primary.At, a.At)).ThenBy(a => a.Id).Take(16).ToArray();

    private void AreaAttack(Connection client, SavedCharacter character, SkillDefinition skill, WorldActor primary, uint normal)
    {
        if (skill.AreaRadius <= 0) return;
        var ratings = CombatRatings(WeaponMode(character));
        foreach (var actor in AreaCreatures(client, primary, skill.AreaRadius))
        {
            if (!CombatRules.PlayerHits(character, actor, ratings.Attack, ratings.Defense)) continue;
            Provoke(actor, character.Id);
            HurtCreature(client, character, actor, normal, skill.Name, attack: true);
            if (actor.Health > 0) ApplyToCreature(client, character, skill, actor);
        }
    }

    /// <summary>A skill's target effects on a creature it hit or was aimed at. Returns how many took hold.</summary>
    private int ApplyToCreature(Connection client, SavedCharacter character, SkillDefinition skill, WorldActor actor)
    {
        var rank = RankOf(character, skill);
        var applied = 0;
        foreach (var effect in EffectsOf(skill.TargetEffects).Where(e => e.Harmful))
        {
            if (actor.Health == 0) break;
            switch (effect.Kind)
            {
                case EffectKind.InstantVital when effect.Vital == 1 && effect.At(rank) < 0:
                    HurtCreature(client, character, actor, (uint)Math.Max(1, -Balanced(skill, effect.ChangeAt(rank))), skill.Name, attack: true);
                    applied++;
                    break;
                case EffectKind.VitalOverTime when effect.Vital == 1 && effect.At(rank) < 0:
                    var hurt = Math.Min(-1, Balanced(skill, effect.ChangeAt(rank))); // the live world's balancing of this skill
                    actor.Effects.RemoveAll(e => e.Effect.Record == effect.Record);
                    actor.Effects.Add(new ActiveEffect { Effect = effect, Source = skill.Name, Change = hurt, Caster = character.Id,
                        EndsAt = Elapsed + effect.Duration, NextTick = Elapsed + effect.Tick });
                    client.Send(Script2002.Chat($"Your {skill.Name} will hurt {actor.Name} for {KingslandScale.Shown(KingslandScale.Damage(-hurt, character.Level))} every {effect.Tick:0} seconds for {effect.Duration:0} seconds.", 2));
                    applied++;
                    break;
                case EffectKind.Stun:
                    actor.StunnedUntil = Math.Max(actor.StunnedUntil, Elapsed + effect.Duration);
                    actor.NextAttack = Math.Max(actor.NextAttack, actor.StunnedUntil);
                    client.Send(Script2002.Chat($"{actor.Name} is stunned for {effect.Duration:0} seconds.", 2));
                    applied++;
                    break;
                case EffectKind.Modifier:
                case EffectKind.Opening:
                    AddTimedEffect(actor.Effects, character.Id, rank, skill.Name, effect);
                    client.Send(Script2002.Chat($"{skill.Name} affects {actor.Name} for {effect.Duration:0} seconds.", 2));
                    applied++;
                    break;
            }
        }
        if (applied > 0 && actor.Health > 0 && actor.Attacker == 0) Provoke(actor, character.Id);
        return applied;
    }

    /// <summary>Beneficial effects on a player (the user or another). Returns how many took hold.</summary>
    private int ApplyToPlayer(Connection caster, SavedCharacter character, SkillDefinition skill, IEnumerable<SkillEffect> effects, Connection target, bool userEffects = false)
    {
        if (target.Playing is not { Health: > 0 } who) return 0;
        var rank = RankOf(character, skill);
        var applied = 0;
        foreach (var effect in effects.Where(e => !e.Harmful || e.Kind == EffectKind.Opening || userEffects && e.Kind == EffectKind.Modifier))
        {
            switch (effect.Kind)
            {
                case EffectKind.InstantVital when effect.At(rank) > 0:
                    var gained = Restore(who, effect.Vital, (uint)Math.Max(1, Balanced(skill, effect.ChangeAt(rank))));
                    var what = effect.Vital == 1 ? "health" : "vigor";
                    if (effect.Vital == 1) ShowPlayerDamage(target, character.Id, (int)gained);
                    if (target == caster) caster.Send(Script2002.Chat($"{skill.Name} restores {gained} {what}.", 8));
                    else
                    {
                        caster.Send(Script2002.Chat($"Your {skill.Name} restores {gained} {what} to {who.Name}.", 8));
                        target.Send(Script2002.Chat($"{character.Name}'s {skill.Name} restores {gained} {what}.", 8));
                    }
                    applied++;
                    break;
                case EffectKind.VitalOverTime when effect.At(rank) > 0:
                    var restore = Math.Max(1, Balanced(skill, effect.ChangeAt(rank)));
                    target.Effects.RemoveAll(e => e.Effect.Record == effect.Record);
                    target.Effects.Add(new ActiveEffect { Effect = effect, Source = skill.Name, Change = restore, Caster = character.Id,
                        EndsAt = Elapsed + effect.Duration, NextTick = Elapsed + effect.Tick });
                    target.Send(Script2002.Chat($"{skill.Name} will restore {Told(effect.Vital, (uint)restore, who.Level)} {(effect.Vital == 1 ? "health" : "vigor")} every {effect.Tick:0} seconds for {effect.Duration:0} seconds.", 8));
                    applied++;
                    break;
                case EffectKind.Modifier:
                case EffectKind.Opening:
                    AddTimedEffect(target.Effects, character.Id, rank, skill.Name, effect);
                    who.Health = Math.Min(who.Health, who.HealthCap);
                    who.Vigor = Math.Min(who.Vigor, who.VigorCap);
                    target.Send(Script2002.Chat($"{skill.Name} affects {who.Name} for {effect.Duration:0} seconds.", 8));
                    applied++;
                    break;
            }
        }
        if (applied > 0) { SyncPlayerMovement(target, who); Script2002.SendVitals(target, who); _characters.Save(); }
        return applied;
    }

    /// <summary>A skill's restoring, its amount in the game's own units, on Kingsland's curve at the level of the one restored
    /// (KingslandScale): the points gained.</summary>
    private static uint Restore(SavedCharacter who, uint vital, uint amount)
    {
        if (vital == 1) { var gained = Math.Min(KingslandScale.Health(amount, who.Level), who.HealthCap - Math.Min(who.Health, who.HealthCap)); who.Health += gained; return gained; }
        var more = Math.Min(KingslandScale.Vigor(amount), who.VigorCap - Math.Min(who.Vigor, who.VigorCap)); who.Vigor += more; return more;
    }

    /// <summary>A vital amount in the game's own units as the points it is told in, for someone of <paramref name="level"/>.</summary>
    private static uint Told(uint vital, uint amount, uint level) => vital == 1 ? KingslandScale.Health(amount, level) : KingslandScale.Vigor(amount);

    /// <summary>Damage from an effect (not a weapon hit), in the game's own units: on Kingsland's curve at its caster's level (the
    /// creature's own when nobody's), in whole points off the creature's health; the health bar for everyone
    /// who sees it, and a death.</summary>
    private void HurtCreature(Connection? client, SavedCharacter? character, WorldActor actor, uint amount, string source, bool attack = false)
    {
        // A Game Master's attack (a skill's blow, not its burning afterwards) does GameMasterRules.Blow.
        var dealt = (attack && character is { GameMaster: true } ? GameMasterRules.Blow : KingslandScale.Damage(Math.Max(1, amount), character?.Level ?? actor.Level))
            * CreatureVulnerabilityFactor(actor.Effects) * SlayerFactor(client, actor);
        var damage = KingslandScale.Points(actor.Health, dealt);
        actor.Health -= damage; if (character is not null) RecordDamage(actor, character, damage);
        ShowCreatureDamage(actor, character?.Id ?? actor.Id, -KingslandScale.Floating(damage));
        if (damage > 0) SendCreatureHealth(actor);
        client?.Send(Script2002.Chat($"Your {source} hurts {actor.Name} for {KingslandScale.Shown(damage)} damage.", 2));
        if (actor.Health > 0) return;
        if (client is not null && character is not null) DefeatCreature(client, character, actor);
        else CreatureDies(actor);
    }

    /// <summary>Every tick: effects over time on creatures and players.</summary>
    private void TickEffects(float elapsed)
    {
        if (_world is null) return;
        foreach (var actor in _world.Population.Actors.Values.Where(a => a.IsCreature && a.Effects.Count > 0).ToList())
        {
            if (actor.Health == 0) { actor.Effects.Clear(); continue; }
            foreach (var effect in actor.Effects.ToList())
            {
                while (effect.Effect.Kind == EffectKind.VitalOverTime && actor.Health > 0 && elapsed >= effect.NextTick && effect.NextTick <= effect.EndsAt)
                {
                    effect.NextTick += effect.Effect.Tick;
                    var caster = _clients.Values.FirstOrDefault(c => c.Playing?.Id == effect.Caster && c.SceneReady);
                    HurtCreature(caster, caster?.Playing, actor, (uint)-effect.Change, effect.Source);
                }
                if (elapsed >= effect.EndsAt || actor.Health == 0) actor.Effects.Remove(effect);
            }
        }
        foreach (var client in _clients.Values.Where(c => c.Effects.Count > 0))
        {
            if (client.Playing is not { Health: > 0 } who) { client.Effects.Clear(); continue; }
            var changed = false;
            foreach (var effect in client.Effects.ToList())
            {
                while (effect.Effect.Kind == EffectKind.VitalOverTime && elapsed >= effect.NextTick && effect.NextTick <= effect.EndsAt)
                {
                    effect.NextTick += effect.Effect.Tick;
                    if (effect.Change >= 0)
                    {
                        if (Restore(who, effect.Effect.Vital, (uint)effect.Change) > 0) changed = true;
                    }
                    else
                    {
                        var loss = Told(effect.Effect.Vital, (uint)-effect.Change, who.Level);
                        if (effect.Effect.Vital == 1) who.Health -= Math.Min(who.Health - 1, loss);
                        else who.Vigor -= Math.Min(who.Vigor, loss);
                        changed = true;
                    }
                }
                if (elapsed >= effect.EndsAt)
                {
                    client.Effects.Remove(effect);
                    who.Health = Math.Min(who.Health, who.HealthCap);
                    who.Vigor = Math.Min(who.Vigor, who.VigorCap);
                    changed = true;
                }
            }
            if (changed) { SyncPlayerMovement(client, who); Script2002.SendVitals(client, who); }
        }
    }
}
