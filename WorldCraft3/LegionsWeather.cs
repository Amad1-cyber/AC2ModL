using AC2RE.Definitions;

namespace WorldCraft3;

/// <summary>
/// Dynamic weather for a Legions client copy (World Craft 3's port of World Craft 1's weather; nothing is shared with it). The game's weather is its
/// sky list (portal.dat 0x15000000): the days the client chooses among, each with a weight. The Legions list names three: 0x1A000002, a clear day
/// (50), 0x1A000001, a day with a shower at midday (25), and 0x1A000003, a heavy-rain day of seventeen keyframes that Fallen Kings does not have (25).
/// Each of the first two is thirteen keyframes of fog, light, rain and wind.
/// <para>Three more days are made from the copy's own clear day (so its daylight and climate edits carry over), each changing only the keyframes
/// of its weather: <b>morning mist</b>, <b>drizzle</b> and a <b>storm</b>. The sky list then names the six days with the weights chosen in the Climate tab.
/// Nothing else changes; the client picks the day as it always did. (The Legions clear day's keyframe at the day's 0.6 is at 0.598, so keyframes are
/// matched within 0.003 of a day, where Fallen Kings' were within 0.0015.)</para>
/// </summary>
internal static class LegionsWeather
{
    internal const uint SkyList = 0x15000000, ShowerDay = 0x1A000001, ClearDay = 0x1A000002, HeavyRainDay = 0x1A000003;
    internal const uint MistDay = 0x1A000010, DrizzleDay = 0x1A000011, StormDay = 0x1A000012;
    private const float Tolerance = 0.003f;

    /// <summary>Weights for the six days; 0 leaves a day out of the list. The Legions list is Heavy rain 25, Shower 25, Clear 50.</summary>
    internal sealed record Weights(float Clear, float Shower, float HeavyRain, float Mist, float Drizzle, float Storm)
    {
        internal (uint Day, float Weight)[] Days() =>
            new[] { (ShowerDay, Shower), (ClearDay, Clear), (HeavyRainDay, HeavyRain), (MistDay, Mist), (DrizzleDay, Drizzle), (StormDay, Storm) }.Where(d => d.Item2 > 0).ToArray();
        internal void Validate()
        {
            var all = new[] { Clear, Shower, HeavyRain, Mist, Drizzle, Storm };
            if (all.Any(w => !float.IsFinite(w) || w < 0 || w > 1000) || all.Sum() <= 0)
                throw new InvalidDataException("Weather weights are 0 to 1000 each, and at least one must be above 0.");
        }
    }

    /// <summary>One keyframe's changes; null keeps the clear day's value.</summary>
    internal sealed record Change(float? FogNear = null, float? FogFar = null, float? FogSky = null, (byte R, byte G, byte B)? FogColour = null,
        float? DirectScale = null, float? Rain = null, float? WindX = null, float? WindY = null);

    /// <summary>The weather of each made day, by the keyframe's time of day (the thirteen times of the Legions clear day).</summary>
    private static readonly Dictionary<uint, Dictionary<float, Change>> Patterns = new()
    {
        [MistDay] = new()
        {
            [0.3f] = new(FogNear: -40, FogFar: 160, FogSky: 0.9f, FogColour: (128, 136, 150)),
            [0.45f] = new(FogNear: -40, FogFar: 320, FogSky: 0.7f, FogColour: (150, 156, 166)),
            [0.49f] = new(FogNear: -50, FogFar: 700, FogSky: 0.3f),
        },
        [DrizzleDay] = new()
        {
            [0.45f] = new(FogNear: -60, FogFar: 900, FogSky: 0.4f, FogColour: (150, 152, 158), DirectScale: 0.8f),
            [0.49f] = new(FogNear: -80, FogFar: 600, FogSky: 0.7f, FogColour: (140, 143, 148), DirectScale: 0.6f, Rain: 0.3f, WindX: 0.1f),
            [0.5f] = new(FogNear: -80, FogFar: 550, FogSky: 0.75f, FogColour: (138, 140, 146), DirectScale: 0.6f, Rain: 0.35f, WindX: 0.1f),
            [0.6f] = new(FogNear: -80, FogFar: 550, FogSky: 0.75f, FogColour: (138, 140, 146), DirectScale: 0.6f, Rain: 0.35f, WindX: 0.1f),
            [0.636f] = new(FogNear: -80, FogFar: 600, FogSky: 0.7f, FogColour: (142, 145, 150), DirectScale: 0.6f, Rain: 0.3f, WindX: 0.1f),
            [0.7f] = new(FogNear: -80, FogFar: 650, FogSky: 0.65f, FogColour: (150, 154, 160), DirectScale: 0.65f, Rain: 0.25f),
            [0.8f] = new(FogNear: -80, FogFar: 900, FogSky: 0.5f, FogColour: (156, 160, 166), DirectScale: 0.75f, Rain: 0.1f),
        },
        [StormDay] = new()
        {
            [0.45f] = new(FogNear: -80, FogFar: 800, FogSky: 0.5f, FogColour: (110, 114, 122), DirectScale: 0.7f, WindX: 0.3f),
            [0.49f] = new(FogNear: -130, FogFar: 380, FogSky: 0.9f, FogColour: (84, 88, 96), DirectScale: 0.45f, Rain: 0.6f, WindX: 0.5f, WindY: 0.2f),
            [0.5f] = new(FogNear: -150, FogFar: 170, FogSky: 1f, FogColour: (70, 73, 80), DirectScale: 0.3f, Rain: 1f, WindX: 0.9f, WindY: 0.35f),
            [0.6f] = new(FogNear: -150, FogFar: 170, FogSky: 1f, FogColour: (70, 73, 80), DirectScale: 0.3f, Rain: 1f, WindX: 0.9f, WindY: 0.35f),
            [0.636f] = new(FogNear: -130, FogFar: 420, FogSky: 0.85f, FogColour: (96, 100, 108), DirectScale: 0.5f, Rain: 0.5f, WindX: 0.5f, WindY: 0.2f),
            [0.7f] = new(FogNear: -100, FogFar: 900, FogSky: 0.4f, FogColour: (140, 150, 160), DirectScale: 0.8f, Rain: 0.1f, WindX: 0.2f),
        },
    };

    private static float? Match(IEnumerable<float> times, float beginTime) =>
        times.Where(t => MathF.Abs(t - beginTime) < Tolerance).OrderBy(t => MathF.Abs(t - beginTime)).Cast<float?>().FirstOrDefault();

    /// <summary>
    /// The records to write: the three made days and the sky list with the chosen weights, each read back before it is returned.
    /// <paramref name="clear"/> is the copy's clear day as it will be written (after any climate edits).
    /// </summary>
    internal static Dictionary<uint, byte[]> Records(DatReader dat, Weights weights, byte[]? clear = null)
    {
        weights.Validate();
        var records = new Dictionary<uint, byte[]>();
        clear ??= dat.readFileBytes(new DataId(ClearDay));
        foreach (var (day, pattern) in Patterns) records[day] = MakeDay(clear, day, pattern);
        records[SkyList] = SkyListRecord(dat.readFileBytes(new DataId(SkyList)), weights.Days());
        return records;
    }

    /// <summary>The clear day under a new identity, its weather keyframes changed; every other byte kept.</summary>
    internal static byte[] MakeDay(byte[] clear, uint id, IReadOnlyDictionary<float, Change> pattern)
    {
        using var r = new AC2Reader(new MemoryStream(clear));
        var source = new CDayDesc(r);
        if (source.did.id != ClearDay || r.BaseStream.Position != clear.Length) throw new InvalidDataException("Unknown native clear-day layout.");
        var day = (byte[])clear.Clone();
        BitConverter.GetBytes(id).CopyTo(day, 4);
        r.BaseStream.Position = 8;
        var count = r.ReadUInt32();
        var used = new HashSet<float>();
        for (var i = 0; i < count; i++)
        {
            var at = (int)r.BaseStream.Position; var hour = new CDayDesc.SkyTimeOfDay(r); var end = (int)r.BaseStream.Position;
            if (Match(pattern.Keys, hour.beginTime) is not { } time) continue;
            used.Add(time);
            var change = pattern[time];
            void Float(int offset, float value) => BitConverter.GetBytes(value).CopyTo(day, offset);
            if (change.FogNear is { } near) Float(at + 4, near);
            if (change.FogFar is { } far) Float(at + 8, far);
            if (change.FogSky is { } sky) Float(at + 12, sky);
            if (change.FogColour is { } c) { day[at + 16] = c.R; day[at + 17] = c.G; day[at + 18] = c.B; }
            if (change.DirectScale is { } scale) Float(at + 20, hour.directBrightness * scale);
            if (change.Rain is { } rain) Float(end - 12, rain);
            if (change.WindX is { } wx) Float(end - 8, wx);
            if (change.WindY is { } wy) Float(end - 4, wy);
        }
        if (used.Count != pattern.Count) throw new InvalidDataException($"The clear day lacks a keyframe the weather {id:X8} needs.");
        using var back = new AC2Reader(new MemoryStream(day));
        var made = new CDayDesc(back);
        if (back.BaseStream.Position != day.Length || made.did.id != id || made.hours.Count != source.hours.Count || made.objects.Count != source.objects.Count)
            throw new InvalidDataException($"Weather day {id:X8} read-back failed.");
        foreach (var (hour, before) in made.hours.Zip(source.hours))
        {
            var time = Match(pattern.Keys, hour.beginTime);
            var expectedRain = time is { } t && pattern[t].Rain is { } rain ? rain : before.rainAmount;
            if (hour.beginTime != before.beginTime || hour.rainAmount != expectedRain) throw new InvalidDataException($"Weather day {id:X8} read-back failed.");
        }
        return day;
    }

    /// <summary>The sky list with its days replaced (identity, version, tick sizes and game time kept).</summary>
    internal static byte[] SkyListRecord(byte[] list, (uint Day, float Weight)[] days)
    {
        using var r = new AC2Reader(new MemoryStream(list));
        var sky = new CSkyDesc(r);
        if (sky.did.id != SkyList || r.BaseStream.Position != list.Length) throw new InvalidDataException("Unknown native sky-list layout.");
        const int header = 4 + 4 + 8 * 4 + 4; // version, identity, four tick sizes, game time
        var written = new byte[header + 4 + days.Length * 8];
        list.AsSpan(0, header).CopyTo(written);
        BitConverter.GetBytes((uint)days.Length).CopyTo(written, header);
        for (var i = 0; i < days.Length; i++)
        {
            BitConverter.GetBytes(days[i].Day).CopyTo(written, header + 4 + i * 8);
            BitConverter.GetBytes(days[i].Weight).CopyTo(written, header + 8 + i * 8);
        }
        using var back = new AC2Reader(new MemoryStream(written));
        var check = new CSkyDesc(back);
        if (back.BaseStream.Position != written.Length || check.did.id != SkyList || check.gameTimeDid.id != sky.gameTimeDid.id ||
            !check.days.Select(d => (d.dayDescDid.id, d.frequency)).SequenceEqual(days.Select(d => (d.Day, d.Weight))))
            throw new InvalidDataException("Sky-list read-back failed.");
        return written;
    }

    internal static string Name(uint day) => day switch
    {
        ClearDay => "clear", ShowerDay => "midday shower", HeavyRainDay => "heavy rain", MistDay => "morning mist", DrizzleDay => "drizzle", StormDay => "storm", _ => $"{day:X8}",
    };
}
