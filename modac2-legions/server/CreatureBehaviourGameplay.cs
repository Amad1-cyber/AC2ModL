using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>How a creature turns on a player and lets one go (Kingsland's rules: <see cref="CreatureAggression"/>).</summary>
internal sealed partial class GameServer
{
    /// <summary>
    /// A creature turns on a player: it noticed them, or they struck it (a blow, a skill, an effect). They become its prey. One
    /// that was not already fighting gets angry at once (0.4.53, your "when struck ... approach the player and get angry and
    /// fight"): it takes its fighting stance and, where its model has the 2002 data's taunt (Melee_Taunt1), taunts them.
    /// </summary>
    private void Provoke(WorldActor actor, ulong player)
    {
        var calm = actor.Attacker == 0;
        actor.Attacker = player; actor.LostSince = 0;
        if (!calm || actor.Health == 0 || _world is null) return;
        actor.FleeUntil = 0; actor.LastSeenAt = null; // a new hunt (a flight that a release cut short does not carry over)
        var animations = _world.Population.Animations;
        if (actor.Mode != MonsterMode && animations.HasMode(actor.Visual, MonsterMode))
        {
            actor.Mode = MonsterMode;
            Broadcast(actor, new RawMessage(0x10082, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
            { w.Write(actor.Id); w.Write(actor.Instance); w.Write(++actor.VisualStamp); w.Write(actor.Mode); })));
        }
        if (actor.Mode == MonsterMode && animations.Supports(actor.Visual, MonsterMode, CreatureAggression.TauntBehavior))
            Broadcast(actor, Behavior(actor.Id, actor.Instance, ++actor.VisualStamp, CreatureAggression.TauntBehavior, target: player));
    }

    /// <summary>A creature calls off its hunt: it walks home (where it recovers) and looks for no one on the way.</summary>
    private static void GiveUp(WorldActor actor, float elapsed)
    {
        actor.Attacker = 0; actor.NextAggroCheck = elapsed + 3;
        actor.FleeUntil = 0; actor.LostSince = 0; actor.LastSeenAt = null; actor.Chase = new();
    }
}
