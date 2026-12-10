// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Harmful effects on players (1.0.00 list: "harmful effects, stuns/curses/debuffs and vulnerabilities; resistance and stacking").
/// A creature's spell that lands (a role with <c>afflicts</c> in content/creature-roles.json) also puts the harmful over-time,
/// stun and modifier effects of that skill, read from the installed 2002 data, on the player it hit, at the creature's level.
/// Kingsland's rules where the 2002 client has none: an effect of the same record or the same equivalence class and stats is
/// refreshed, never stacked (as <c>AddTimedEffect</c> does for a player's own); a stun is cut to at most 4 seconds (StunRule) and after it
/// ends the player is immune to stuns for 6 seconds, so a stun cannot be chained; an effect over time never kills (health stays at 1
/// or more, as a player's own burning does).
/// </summary>
internal sealed partial class GameServer
{

    /// <summary>Puts a creature spell's harmful effects on a player. Returns how many took hold.</summary>
    private int AfflictPlayer(WorldActor actor, Connection target, SavedCharacter who, CreatureRole role)
    {
        if (role.AfflictsId == 0 || _world is null || !_world.Population.Skills.TryGetValue(role.AfflictsId, out var skill) || who.Health == 0) return 0;
        var rank = Math.Max(1, actor.Level);
        var applied = 0;
        foreach (var effect in EffectsOf(skill.TargetEffects).Where(e => e.Harmful))
        {
            switch (effect.Kind)
            {
                case EffectKind.VitalOverTime when effect.At(rank) < 0:
                    var change = Math.Min(-1, effect.ChangeAt(rank));
                    target.Effects.RemoveAll(e => e.Effect.Record == effect.Record || effect.Class != 0 && e.Effect.Class == effect.Class && e.Effect.Kind == effect.Kind && e.Effect.Vital == effect.Vital);
                    target.Effects.Add(new ActiveEffect { Effect = effect, Source = skill.Name, Change = change, Caster = actor.Id,
                        EndsAt = Elapsed + effect.Duration, NextTick = Elapsed + effect.Tick });
                    target.Send(Script2002.Chat($"{actor.Name}'s {skill.Name} will hurt you for {Told(effect.Vital, (uint)-change, who.Level)} every {effect.Tick:0} seconds for {effect.Duration:0} seconds.", 2));
                    applied++;
                    break;
                case EffectKind.Stun:
                    var seconds = StunRule.Seconds(Elapsed, target.StunImmuneUntil, effect.Duration);
                    if (seconds == 0) { target.Send(Script2002.Chat("You resist the stun.", 2)); break; }
                    target.StunnedUntil = Math.Max(target.StunnedUntil, Elapsed + seconds);
                    target.StunImmuneUntil = target.StunnedUntil + StunRule.Immunity;
                    if (effect.Stats.Length != 0) AddTimedEffect(target.Effects, actor.Id, rank, skill.Name, effect with { Duration = seconds });
                    target.Send(Script2002.Chat($"{actor.Name}'s {skill.Name} stuns you for {seconds:0} seconds.", 2));
                    applied++;
                    break;
                case EffectKind.Modifier:
                    AddTimedEffect(target.Effects, actor.Id, rank, skill.Name, effect);
                    who.Health = Math.Min(who.Health, who.HealthCap);
                    who.Vigor = Math.Min(who.Vigor, who.VigorCap);
                    target.Send(Script2002.Chat($"{actor.Name}'s {skill.Name} afflicts you for {effect.Duration:0} seconds.", 2));
                    applied++;
                    break;
            }
        }
        if (applied > 0) { SyncPlayerMovement(target, who); Script2002.SendVitals(target, who); }
        return applied;
    }
}

