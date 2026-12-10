// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;
namespace MODAC2.Server;

/// <summary>
/// The vaults' story shards in play (VaultShards.cs; 0.4.60, your "Arwic glyph does not have a crystal at the end of it, that
/// tells the story"). Using a shard (a double-click, an attack, or a skill) shows its vision: the character prays before it,
/// the chat tells its story, and the launcher on the player's own PC plays its
/// film over the game (0.4.64, your "the shard still does not load a video"), with the Shard's protection meanwhile (no fight
/// starts, those already fighting let go). The first vision of each shard gives a great reward of experience and finishes that vault's retail shard quest
/// ("Use the Arwic Shard.").
/// </summary>
internal sealed partial class GameServer
{
    private static bool Seen(SavedCharacter character, VaultShards.Shard shard) =>
        character.ShardsSeen.Contains(shard.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>How near (metres) one may use a shard: the crystal is large and stands on a raised floor.</summary>
    internal const float ShardReach = 8;

    /// <summary>Whether a world object is a vault's story shard.</summary>
    private bool IsShard(WorldActor actor) => _world?.Population.Shards.Of(actor.Id) is not null;

    /// <summary>A world object used: true when it is a vault's shard (its vision is shown again whenever it is used).</summary>
    private bool UseVaultShard(Connection client, SavedCharacter character, WorldActor actor)
    {
        if (_world?.Population.Shards.Of(actor.Id) is not { } shard) return false;
        ShowVision(client, character, shard);
        client.WorldUseReadyAt = Elapsed + 2;
        return true;
    }

    /// <summary>
    /// A shard attacked or a skill used on it (your "the shard is there now but not use-able": the game's attack and skill buttons
    /// were the way people tried it): its vision instead, within reach. True when the target is a shard.
    /// </summary>
    private bool TouchShard(Connection client, SavedCharacter character, ulong target)
    {
        if (_world is null || !_world.Population.Actors.TryGetValue(target, out var actor) || _world.Population.Shards.Of(actor.Id) is not { } shard) return false;
        client.Attacking = false;
        if (WorldPopulation.Distance(Position(character), actor.At) > ShardReach)
        { client.Send(Script2002.Chat($"Come closer to the {shard.Name} to see its vision.", Vision)); return true; }
        ShowVision(client, character, shard);
        return true;
    }

    /// <summary>The vision's lines are Broadcast text (0x100), which every chat tab shows (Script2002.OptionsWords).</summary>
    internal const uint Vision = 0x100;

    private void ShowVision(Connection client, SavedCharacter character, VaultShards.Shard shard)
    {
        var shards = _world!.Population.Shards;
        var first = !Seen(character, shard);
        // The character kneels in prayer before the crystal (the game's own "pray" emote), out of combat first.
        if (client.Attacking || client.CombatMode != PeaceMode) { client.Attacking = false; SetCombat(client, false); }
        if (_world.Population.Emotes.Values.FirstOrDefault(e => e.Command.Equals("pray", StringComparison.OrdinalIgnoreCase)) is { } pray &&
            _world.Population.Animations.Supports(Appearance.Find(character.Species, character.Sex)!.Visual, PeaceMode, pray.Behavior))
            BroadcastPlayer(client, new RawMessage(0x1007F, OrderingType.VISUAL_ORDERED, Script2002.Build(w =>
            {
                w.Write(character.Id); w.Write(character.Instance); w.Write(++client.BehaviorStamp);
                foreach (var word in pray.Parameters) w.Write(word);
            })));
        client.Send(Script2002.Chat($"The {shard.Name} glows, and a vision of Dereth's past fills your sight" +
                                    (shard.Title.Length > 0 ? $": {shard.Title}." : "."), Vision));
        client.Send(Script2002.Chat(shard.Story, Vision));
        // Its vision in the game itself (0.4.64, your "the shard is suppose to fill in the story GUI in the game" and "the circle
        // must be checked after activating it"): its Story scene played by the game's own scene player, and added to the Quest
        // panel's Story page; the character stays where it is, protected while it plays.
        var seconds = PlayStoryScene(client, shard);
        if (shard.Film.Scene != 0 && !character.StoryScenes.Contains(shard.Film.Scene)) { character.StoryScenes.Add(shard.Film.Scene); _characters.Save(); }
        GrantStoryScene(client, shard.Film.Scene);
        client.VisionUntil = Elapsed + Math.Max(4, seconds);
        if (seconds > 0) client.ProtectedUntil = Math.Max(client.ProtectedUntil, Elapsed + seconds + 5);
        // The game's own Shard Protection: "Protects you from damage for a short period while viewing the vision from the shard.
        // It will expire if you attack or use a portal." (an attack ends ProtectedUntil; a portal's arrival sets its own).
        if (shards.ProtectSeconds > 0)
        {
            client.ProtectedUntil = Math.Max(client.ProtectedUntil, Elapsed + shards.ProtectSeconds);
            foreach (var pursuer in _world.Population.Actors.Values.Where(a => a.IsCreature && a.Attacker == character.Id))
            { pursuer.Attacker = 0; pursuer.NextAggroCheck = client.ProtectedUntil; }
            client.Send(Script2002.Chat("You are protected by the Shard's magic.", Vision));
        }
        if (!first) return;
        character.ShardsSeen.Add(shard.Name);
        var level = Math.Max(1u, shard.Vault.Entrance?.RequiredLevel ?? 1);
        var reward = (uint)Math.Min(uint.MaxValue,
            PlayerProgression.ForNumber(level + shards.RewardLevels).Experience - PlayerProgression.ForNumber(level).Experience);
        reward = AwardExperience(client, character, reward); // what was given, worn items' bonus included, is what the line says
        client.Send(Script2002.Chat($"You have witnessed a secret from Dereth's past{(reward > 0 ? $", and gain {reward:#,0} experience" : "")}.", Vision));
        RecordShardSeen(client, character, shard.Vault.Glyph); // that vault's retail shard quest (RetailQuestGameplay.cs)
        _characters.Save();
        Log.Info($"{character.Name} saw the vision of the {shard.Name} ({reward} experience).");
    }

    /// <summary>Seconds each line of a vision is shown when its scene is not in the data (one keyframe each).</summary>
    internal const double SceneLineSeconds = 7;

    /// <summary>
    /// The shard's Story scene played by the game's own scene player (<c>WM_Quest</c> 0x82130021 PlayScenes, a gmSceneInfoList,
    /// native 0xA4, of one gmSceneInfo: 2002 stream 0x59CC20). From the data's own scene (StoryScenes, 0.4.65): its name, its
    /// pictures and music, keyframe by keyframe, each text keyframe told with the shard's subtitle for its key (the 2002 English
    /// data left them empty); a text keyframe without one keeps its picture and loses its empty text. A scene the data lacks is
    /// told as text keyframes of the shard's lines. Returns its length in seconds (0 without a scene).
    /// </summary>
    private float PlayStoryScene(Connection client, VaultShards.Shard shard)
    {
        var id = shard.Film.Scene;
        if (id == 0 || _world is null) return 0;
        var (act, number) = VaultShards.ActOf(id);
        var scene = _world.Population.Scenes.All.GetValueOrDefault(id);
        var lines = shard.Film.Lines;
        double seconds = 0;
        client.Send(Script2002.Call(0x82130021, Script2002.Build(w =>
        {
            foreach (var word in new uint[] { 5, 1, 1, 0x44000100, 0, 0xFFFF00A4 }) w.Write(word);
            w.Write(1u);
            w.Write(id);
            if (scene is not null) { w.Write(scene.NameKey); w.Write(scene.NameTable); w.Write(0u); } // the data's own name ("Cragstone's Fall")
            else new StringInfo(shard.Title.Length > 0 ? shard.Title : shard.Name).write(w);
            w.Write(scene?.Act ?? act); w.Write(scene?.Number ?? number); w.Write(0u); w.Write(1u);
            if (scene is not null)
            {
                w.Write((uint)scene.Keyframes.Count);
                foreach (var k in scene.Keyframes)
                {
                    var told = (k.Tracks & StoryScenes.TextTrack) != 0 && shard.Film.Subtitles.TryGetValue(k.TextKey, out var subtitle) ? subtitle : null;
                    w.Write(id); w.Write(k.Frame); w.Write(k.Seconds); w.Write(k.Video); w.Write(k.Audio); w.Write(k.Voice);
                    if (told is not null) new StringInfo(told).write(w);
                    else { w.Write(0u); w.Write(0u); w.Write(0u); }
                    w.Write(0u); // the plain-text string: empty
                    w.Write(told is not null ? k.Tracks : k.Tracks & ~StoryScenes.TextTrack);
                    seconds += k.Seconds;
                }
            }
            else
            {
                w.Write((uint)lines.Length);
                for (var i = 0; i < lines.Length; i++)
                {
                    w.Write(id); w.Write((uint)i); w.Write(SceneLineSeconds);
                    w.Write(0u); w.Write(0u); w.Write(0u);
                    new StringInfo(lines[i]).write(w);
                    w.Write(0u); w.Write(StoryScenes.TextTrack);
                    seconds += SceneLineSeconds;
                }
            }
            w.Write(0u);
        })));
        Log.Info($"{client.Playing?.Name}'s game is sent the Story scene 0x{id:X8} of the {shard.Name} " +
                 (scene is not null ? $"({scene.Keyframes.Count} keyframes from the data, {scene.Keyframes.Count(k => (k.Tracks & StoryScenes.TextTrack) != 0 && shard.Film.Subtitles.ContainsKey(k.TextKey))} subtitled)."
                                    : $"({lines.Length} line(s); the data has no such scene)."));
        return (float)seconds;
    }

    /// <summary>
    /// A Story scene added to the Quest panel's Story page, its circle checked (<c>WM_Quest</c> 0x82130023 UpdateStoryQuest_Done:
    /// status 0, add, the scene id; AC2RE and Pyrealium's layout).
    /// </summary>
    private static void GrantStoryScene(Connection client, uint scene)
    {
        if (scene == 0) return;
        client.Send(Script2002.Call(0x82130023, Script2002.Build(w =>
        {
            Script2002.Integer(w, 0); Script2002.Integer(w, 1); Script2002.Integer(w, scene);
        })));
    }

    /// <summary>At world entry, before the session's act registry is sent: the Story scene of every shard the character saw before
    /// shards had scenes (0.4.63 and earlier).</summary>
    private void RecordSeenStoryScenes(SavedCharacter character)
    {
        if (_world is null) return;
        foreach (var shard in _world.Population.Shards.All.Where(s => Seen(character, s) && s.Film.Scene != 0))
            if (!character.StoryScenes.Contains(shard.Film.Scene)) character.StoryScenes.Add(shard.Film.Scene);
    }
}
