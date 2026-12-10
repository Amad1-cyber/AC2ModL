// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// A level reached gets the 2002 game's own level-up effect, a minute of protective light motes and its victory cheer. The custom
/// victory dance was retired in build 145 to keep the level-up closer to the original game's behavior.
/// <list type="bullet">
/// <item>the game's level-up effect (FX levelup 0x41000001, in effect table 0x1E000057, which every player body's table names): a
/// burst of light motes with its chime, about three seconds (particle system 0x39000000: three emitters, 500 motes in all);</item>
/// <item>then light motes around the body for <see cref="CelebrationSeconds"/>: the game's lifestone-protection glimmer
/// (Lifestone_Prot 0x4100000F, table 0x1E000056, also in every player body's table; particle system 0x3900013F, the level-up's own
/// mote material 0x31000109, emitting without end until it is taken away; no sound), taken away when the minute is up, or when the
/// character dies or leaves. The first try used the game's arrival sparkles (Enter_World 0x41000010), but the game keeps a body
/// unseen while those run, as it does while a character arrives: the real-game check of 30 November showed only the staff;</item>
/// <item>the victory cheer (Victory_Emote1 0x4100006F), at once, in whatever stance the character is in (the player bodies' motion
/// table 0x44000001 has it in peace, music and every fighting stance but the casters').</item>
/// </list>
/// @celebrate (a development world's command) plays the effect, motes and cheer without a level.
/// </summary>
internal sealed partial class GameServer
{
    internal const float CelebrationSeconds = 60;
    private const uint LevelUpEffect = 0x41000001, LevelUpSparkles = 0x4100000F, VictoryCheer = 0x4100006F;
    /// <summary>The cheer's approximate length; player emotes are held until it ends.</summary>
    private const float CheerSeconds = 3.5f;

    /// <summary>An effect from the object's own effect tables, started or stopped (Physics__DoFX 0x100A0 and Physics__StopFX 0x100A1,
    /// as the selected creature's glow uses them: TargetGlow).</summary>
    internal static RawMessage DoFx(ulong id, ushort instance, ushort stamp, uint effect, bool on = true) =>
        new(on ? 0x100A0u : 0x100A1u, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
        {
            w.Write(id); w.Write(instance); w.Write(stamp); w.Write(effect);
            if (on) w.Write(1f);
        }));

    /// <summary>Starts the level-up burst, the minute of motes and the victory cheer.</summary>
    private void Celebrate(Connection client)
    {
        if (client.Playing is not { Health: > 0 } who || !client.SceneReady) return;
        if (client.CelebrationEndsAt > 0) // a second level within the minute: the motes go on, from now
            BroadcastPlayer(client, DoFx(who.Id, who.Instance, ++client.BehaviorStamp, LevelUpSparkles, on: false));
        BroadcastPlayer(client, DoFx(who.Id, who.Instance, ++client.BehaviorStamp, LevelUpEffect));
        BroadcastPlayer(client, DoFx(who.Id, who.Instance, ++client.BehaviorStamp, LevelUpSparkles));
        var visual = Appearance.Find(who.Species, who.Sex)?.Visual ?? 0;
        if (_world?.Population.Animations.Supports(visual, client.CombatMode, VictoryCheer) == true && Elapsed >= client.StunnedUntil)
            BroadcastPlayer(client, Behavior(who.Id, who.Instance, ++client.BehaviorStamp, VictoryCheer));
        client.CelebrationEndsAt = Elapsed + CelebrationSeconds;
        client.NextEmote = Elapsed + CheerSeconds; // the cheer is not cut short by an emote of one's own
    }

    /// <summary>Ends the motes when their minute is up, or when the character dies or leaves the world.</summary>
    private void EndCelebration(Connection client)
    {
        if (client.CelebrationEndsAt <= 0) return;
        client.CelebrationEndsAt = 0;
        if (client.Playing is { } who && client.SceneReady)
            BroadcastPlayer(client, DoFx(who.Id, who.Instance, ++client.BehaviorStamp, LevelUpSparkles, on: false));
    }

    /// <summary>Ends the level-up motes when their minute is up.</summary>
    private void TickCelebrations()
    {
        foreach (var client in _clients.Values.Where(c => c.CelebrationEndsAt > 0).ToList())
        {
            if (client.Playing is not { Health: > 0 } || !client.SceneReady || Elapsed >= client.CelebrationEndsAt)
            { EndCelebration(client); continue; }
        }
    }
}
