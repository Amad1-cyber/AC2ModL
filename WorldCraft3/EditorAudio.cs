using System.Buffers.Binary;
using System.Windows.Media;
using System.Windows.Threading;
using AC2RE.Definitions;

namespace WorldCraft3;

/// <summary>Separate preview channels for the landscape and editor sound effects.</summary>
internal sealed class EditorAudio : IDisposable
{
    private readonly MediaPlayer _wind = new(), _ambient = new(), _effect = new();
    private readonly DispatcherTimer _sounds = new() { Interval = TimeSpan.FromSeconds(7) };
    private readonly Func<byte?> _groundType;
    private readonly Dictionary<uint, string> _files = new();
    private readonly Dictionary<byte, uint> _sceneSounds = new();
    private readonly Dictionary<uint, CAmbientSoundInfo> _ambience = new();
    private readonly Random _random = new();
    private NativeModels? _assets;
    private string? _folder, _windFile;
    internal bool AmbienceEnabled { get; private set; }
    internal bool EffectsEnabled { get; private set; }
    internal IEnumerable<string> SoundIds => _assets?.SoundRecords.OrderBy(id => id.id).Select(id => id.id.ToString("X8")) ?? [];

    public EditorAudio(Func<byte?> groundType)
    {
        _groundType = groundType;
        _wind.Volume = .30;
        _ambient.Volume = .35;
        _effect.Volume = .45;
        _wind.MediaEnded += (_, _) => { if (AmbienceEnabled) { _wind.Position = TimeSpan.Zero; _wind.Play(); } };
        _sounds.Tick += (_, _) => PlayLandscapeSound();
    }

    public void SwitchSource(NativeModels? assets)
    {
        _effect.Close();
        _ambient.Close();
        ClearFiles(wind: false);
        _assets = assets;
        _sceneSounds.Clear();
        _ambience.Clear();
        if (assets is null) return;
        try
        {
            using var scene = assets.OpenRecord(new DataId(0x11000000));
            if (scene is not null)
            {
                _ = scene.ReadUInt32();
                if (scene.ReadDataId().id != 0x11000000) return;
                var count = scene.ReadUInt32();
                for (var i = 0; i < count && count <= 512; i++)
                {
                    var type = (byte)(scene.ReadUInt32() & 0x7F);
                    _sceneSounds[type] = scene.ReadUInt32();
                    var choices = scene.ReadUInt32();
                    if (choices > 256 || scene.BaseStream.Position + choices * 8 > scene.BaseStream.Length) break;
                    scene.BaseStream.Position += choices * 8;
                }
            }
            using var sound = assets.OpenRecord(new DataId(0x10000000));
            if (sound is not null)
                foreach (var ambient in new CSoundDesc(sound).sounds) _ambience.TryAdd(ambient.soundType, ambient);
        }
        catch (Exception ex) when (NativeModels.CanSkip(ex)) { }
    }

    public void SetAmbience(bool enabled)
    {
        if (AmbienceEnabled == enabled) return;
        if (enabled)
        {
            _windFile ??= WriteFile("wind.wav", WindWave());
            Play(_wind, _windFile);
            _sounds.Start();
        }
        else
        {
            _sounds.Stop();
            _wind.Close();
            _ambient.Close();
        }
        AmbienceEnabled = enabled;
    }

    public void SetEffects(bool enabled)
    {
        EffectsEnabled = enabled;
        if (!enabled) _effect.Close();
    }

    public void Cue()
    {
        if (EffectsEnabled) PlayEffect(0x0C000001);
    }

    public bool PlayEffect(uint id)
    {
        if (!EffectsEnabled || WaveFile(id) is not { } wave) return false;
        Play(_effect, wave);
        return true;
    }

    private void PlayLandscapeSound()
    {
        if (_assets is null || _groundType() is not { } ground || !_sceneSounds.TryGetValue(ground, out var type) ||
            !_ambience.TryGetValue(type, out var ambient)) return;
        var sounds = ambient.intermittentSounds.Where(s => s.objDid.id >> 24 == 0x2A).DistinctBy(s => s.objDid).ToArray();
        if (sounds.Length == 0) return;
        var sound = sounds[_random.Next(sounds.Length)];
        try
        {
            using var reader = _assets.OpenRecord(sound.objDid);
            if (reader is not null && WaveFile(new SoundInfo(reader).objDid.id) is { } wave)
                Play(_ambient, wave);
        }
        catch (Exception ex) when (NativeModels.CanSkip(ex)) { }
    }

    private string? WaveFile(uint id)
    {
        if (_files.TryGetValue(id, out var file)) return file;
        if (ReadNativeWave(_assets, id) is not { } wav) return null;
        return _files[id] = WriteFile($"{id:X8}.wav", wav);
    }

    internal static byte[]? ReadNativeWave(NativeModels? assets, uint id)
    {
        if (id >> 24 != 0x0C) return null;
        try
        {
            using var input = assets?.OpenRecord(new DataId(id));
            if (input is null || input.BaseStream.Length < 28 || input.ReadUInt32() != id) return null;
            var fmtSize = input.ReadUInt32();
            var samples = input.ReadUInt32();
            if (fmtSize is < 16 or > 256 || samples is 0 or > 8_000_000 || 12L + fmtSize + samples != input.BaseStream.Length) return null;
            var format = input.ReadBytes((int)fmtSize);
            if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1) return null;
            return Wave(format, input.ReadBytes((int)samples));
        }
        catch (Exception ex) when (NativeModels.CanSkip(ex)) { return null; }
    }

    private static byte[] WindWave()
    {
        const int rate = 22050, seconds = 8;
        var pcm = new byte[rate * seconds * 2];
        var random = new Random(6507);
        var low = 0.0;
        var middle = 0.0;
        for (var i = 0; i < rate * seconds; i++)
        {
            var noise = random.NextDouble() * 2 - 1;
            low += (noise - low) * .012;
            middle += (noise - middle) * .075;
            var t = i / (double)rate;
            var gust = .43 + .21 * Math.Sin(t * Math.Tau / seconds) + .13 * Math.Sin(t * Math.Tau * 3 / seconds);
            var fade = Math.Clamp(Math.Min(t, seconds - t) * 8, 0, 1);
            var sample = (short)((low * 6500 + middle * 1800) * gust * fade);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), sample);
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(rate);
        writer.Write(rate * 2); writer.Write((ushort)2); writer.Write((ushort)16);
        return Wave(stream.ToArray(), pcm);
    }

    private static byte[] Wave(byte[] format, byte[] samples)
    {
        var padding = (format.Length & 1) + (samples.Length & 1);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8); writer.Write(20 + format.Length + samples.Length + padding); writer.Write("WAVEfmt "u8);
        writer.Write(format.Length); writer.Write(format); if ((format.Length & 1) != 0) writer.Write((byte)0);
        writer.Write("data"u8); writer.Write(samples.Length); writer.Write(samples); if ((samples.Length & 1) != 0) writer.Write((byte)0);
        return stream.ToArray();
    }

    private string WriteFile(string leaf, byte[] wav)
    {
        _folder ??= Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"modac2-craft-audio-{Guid.NewGuid():N}")).FullName;
        var file = Path.Combine(_folder, leaf);
        File.WriteAllBytes(file, wav);
        return file;
    }

    private static void Play(MediaPlayer player, string file)
    {
        player.Open(new Uri(file, UriKind.Absolute));
        player.Position = TimeSpan.Zero;
        player.Play();
    }

    private void ClearFiles(bool wind)
    {
        foreach (var file in _files.Values) TryDelete(file);
        _files.Clear();
        if (wind && _windFile is not null) TryDelete(_windFile);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        SetAmbience(false);
        SetEffects(false);
        ClearFiles(wind: true);
        if (_folder is not null)
            try { Directory.Delete(_folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
