// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// The game's own Story scenes, as the 2002 data keeps them (0.4.65, your "when clicking into the Story tablet it shows imagery
/// ... and the text does not show"): each act's record (ActOsteth 0x70001A86, ActLinvak 0x70001A84, ActOmishan 0x70001A85,
/// ActPrologue 0x70001A87) holds its scenes as gmSceneInfo natives (2002 stream 0x59CC20: id, name, act, number, hidden,
/// playable, keyframes; each keyframe 0x59DC10: scene, frame, duration, video, audio and voice records, text, a plain string,
/// the defined tracks). The pictures are 800x450 JPEGs (render surfaces of format 500) and the music a music record (0x2C); the
/// text keys name strings that the 2002 English data left empty, which is why the game wrote "string table error" over the
/// pictures. Kingsland plays a scene with the subtitles content/shards.json gives those keys.
/// </summary>
internal sealed class StoryScenes
{
    internal sealed record Keyframe(uint Frame, double Seconds, uint Video, uint Audio, uint Voice, uint TextKey, uint TextTable, uint Tracks);
    internal sealed record Scene(uint Id, uint NameKey, uint NameTable, uint Act, uint Number, IReadOnlyList<Keyframe> Keyframes)
    {
        public double Seconds => Keyframes.Sum(k => k.Seconds);
    }

    /// <summary>The defined-tracks bits (gmKeyframe::Verify and its dump at 0x59D9B6): picture, music, voice, plain text, text.</summary>
    internal const uint VideoTrack = 1, AudioTrack = 2, VoiceTrack = 4, PlainTextTrack = 8, TextTrack = 0x10;

    private static readonly uint[] ActRecords = [0x70001A86, 0x70001A84, 0x70001A85, 0x70001A87];

    public Dictionary<uint, Scene> All { get; } = new();

    internal static StoryScenes Load(DatReader portal)
    {
        var scenes = new StoryScenes(); var unread = 0;
        foreach (var record in ActRecords.Where(r => portal.contains(new DataId(r))))
        {
            var members = WState.Read(portal.readFileBytes(new DataId(record)));
            foreach (var native in (members ?? []).Select(m => m.Native).OfType<uint[]>().Where(n => n.Length > 9 && n[0] is >= 0x40000006 and <= 0x40000030))
            {
                if (Read(native) is { } scene) scenes.All[scene.Id] = scene; else unread++;
            }
        }
        Log.Info($"Story scenes: {scenes.All.Count} in the installed acts ({string.Join(", ", scenes.All.Values.GroupBy(s => s.Act).Select(g => $"act 0x{g.Key:X8}: {g.Count()}"))}), " +
                 $"{scenes.All.Values.Sum(s => s.Keyframes.Count)} keyframes, {scenes.All.Values.Sum(s => s.Keyframes.Count(k => (k.Tracks & VideoTrack) != 0))} pictures" +
                 (unread > 0 ? $"; {unread} not in the 2002 layout, left out" : "") + ".");
        return scenes;
    }

    /// <summary>One gmSceneInfo native's words: a name and texts as table strings (three words each) and empty plain strings.</summary>
    private static Scene? Read(uint[] w)
    {
        if (w[2] >> 24 != 0x25 || w.Length < 9) return null;
        var count = w[8]; var at = 9;
        if (count > 200 || at + count * 12 > w.Length) return null;
        var keyframes = new List<Keyframe>();
        for (var i = 0; i < count; i++, at += 12)
        {
            // [scene][frame][duration: a double][video][audio][voice][text: key, table, 0][plain string: empty][tracks]
            if (w[at] != w[0] || w[at + 9] != 0 || w[at + 10] != 0) return null;
            var seconds = BitConverter.Int64BitsToDouble((long)w[at + 2] | ((long)w[at + 3] << 32));
            if (!double.IsFinite(seconds) || seconds is < 0 or > 600) return null;
            keyframes.Add(new Keyframe(w[at + 1], seconds, w[at + 4], w[at + 5], w[at + 6], w[at + 7], w[at + 8], w[at + 11]));
        }
        return new Scene(w[0], w[1], w[2], w[4], w[5], keyframes);
    }
}
