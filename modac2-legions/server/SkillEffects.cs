// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>What an effect does, as far as this server applies it.</summary>
internal enum EffectKind { InstantVital, VitalOverTime, Stun, Modifier, Opening }

internal sealed class ActiveEffect
{
    public required SkillEffect Effect { get; init; }
    public required string Source { get; init; }
    public required int Change { get; init; }
    public float Magnitude { get; init; }
    public float Rank { get; init; } = 1;
    public required ulong Caster { get; init; }
    public required float EndsAt { get; init; }
    public float NextTick { get; set; }
}

/// <summary>
/// One effect of a skill, read from the installed 2002 data. A skill's own record names its effects in lists of references
/// (native RList members, raw words <c>[count][member ids]</c>): root word 45 the effects on the target, 31 those on the
/// user, 27 the ones that bar it (Silence, Pacify) and 24 the ones it needs (a combination's opening). An effect record's
/// first member holds the 2002 Effect fields, in the order the game's own constructors set them (InstantVitalEffect fn 0xE,
/// VitalOverTimeEffect fn 0x12 and its setters fn 0x1 and 0x2):
/// <list type="bullet">
/// <item>word 3: 0x10 | vital for an instant change (38 words), 0x80 | vital for a change over time (44 words); vital 1 is
///       health, 2 vigor;</item>
/// <item>word 10: flags, 0x02000000 harmful; word 28: seconds between ticks; word 30: how long it lasts;</item>
/// <item>word 32: the equivalence class (0x37 stun, 0x30 fire, 0x2F bleed, 0x31 disease, 0x32 lightning, 7 healing);</item>
/// <item>the magnitude: two (value, level) points, the later client's FloatScaleDuple ("value at level"): instant words
///       (36 at level 33) and (37 at level 34), over time (40 at level 34) and (41 at level 36), in the data level 50 and
///       level 1 (Ease Suffering heals 25 at level 1 and 250 at level 50: "a small, targeted heal").</item>
/// </list>
/// How the live servers combined them is not in the client (those script functions are DEAD_CODE in its library); reading the
/// value at the skill's rank on the straight line between the two points is this server's reading of the data.
/// </summary>
internal sealed record SkillEffect(uint Record, EffectKind Kind, uint Vital, bool Harmful, float Duration, float Tick,
    float LowLevel, float LowValue, float HighLevel, float HighValue, uint Class)
{
    public uint[] Stats { get; init; } = [];
    private StatScale[] Scales { get; init; } = [];
    public bool Multiplicative { get; init; }
    public uint Type { get; init; }
    // 0x40259 Weapon_Speed (Leaden Weapon), 0x40261 VigorCost (Imbalance), 0x40262 ArmorLevel (Tattercoat): build 172.
    public const uint WeaponSpeed = 0x40259, VigorCost = 0x40261, ArmorLevel = 0x40262;
    public static bool ImplementedStat(uint stat) => stat is 0x40107 or 0x40108 or 0x40125 or 0x40128 or WeaponSpeed or VigorCost or ArmorLevel or
        0x30106 or 0x30107 or 0x3010B or 0x3010C or 0x30129 or 0x301F5 or
        0x800001 or 0x800002 or 0x800007 or 0x800008 or 0x80000C or 0x80000D;
    public const uint StunClass = 0x37;
    public const uint Velocity = 0x30127, Acceleration = 0x30128, CombatAnimation = 0x30129;
    private const uint HarmfulFlag = 0x02000000;
    private sealed record StatScale(uint Stat, float LowLevel, float LowValue, float HighLevel, float HighValue);

    /// <summary>The magnitude at a level (a skill's rank), on the line between the two points, clamped to them.</summary>
    public float At(float level) => ValueAt(level, LowLevel, LowValue, HighLevel, HighValue);

    private static float ValueAt(float level, float lowLevel, float lowValue, float highLevel, float highValue)
    {
        if (highLevel == lowLevel) return highValue;
        var t = Math.Clamp((level - lowLevel) / (highLevel - lowLevel), 0f, 1f);
        return lowValue + (highValue - lowValue) * t;
    }

    /// <summary>The whole-number change at a level; never 0 for an effect that changes a vital.</summary>
    public int ChangeAt(float level)
    {
        var value = At(level);
        if (value == 0) return 0;
        var rounded = (int)MathF.Round(value, MidpointRounding.AwayFromZero);
        return rounded != 0 ? rounded : Math.Sign(value);
    }

    /// <summary>An effect record's root words; null for a kind the server does not apply (buffs, movement, openings…).</summary>
    public static SkillEffect? Read(uint record, uint[] w)
    {
        static float F(uint word) => BitConverter.UInt32BitsToSingle(word);
        static bool Finite(params uint[] words) => words.All(word => float.IsFinite(BitConverter.UInt32BitsToSingle(word)));
        // Word 28, the seconds between ticks, is a whole number in the data (3 for Flame Bolt's burn); word 30 is a float.
        static float Seconds(uint word) => word is > 0 and <= 3600 ? word : F(word);
        if (w.Length < 33) return null;
        var harmful = (w[10] & HarmfulFlag) != 0;
        var vital = w[3] & 0xF;
        if (w.Length == 38 && (w[3] & 0xF0) == 0x10 && vital is 1 or 2 && Finite(w[33], w[34], w[36], w[37]) && F(w[33]) != F(w[34]))
            return new SkillEffect(record, EffectKind.InstantVital, vital, harmful, 0, 0, F(w[34]), F(w[37]), F(w[33]), F(w[36]), w[32]);
        if (w.Length == 44 && (w[3] & 0xF0) == 0x80 && vital is 1 or 2 && Finite(w[30], w[34], w[36], w[40], w[41]) &&
            Seconds(w[28]) is > 0 and <= 600 && F(w[30]) is > 0 and <= 3600)
            return new SkillEffect(record, EffectKind.VitalOverTime, vital, harmful, F(w[30]), Math.Max(1, Seconds(w[28])),
                F(w[36]), F(w[41]), F(w[34]), F(w[40]), w[32]);
        if (w[32] == StunClass && Finite(w[30]) && F(w[30]) is > 0 and <= 60)
            return new SkillEffect(record, EffectKind.Stun, 0, true, F(w[30]), 0, 0, 0, 0, 0, StunClass);
        return null;
    }

    /// <summary>2002 ParameterizedNumericEffect: two (magnitude, level) pairs in words 33,36 and 34,37;
    /// statList is word 29. Encoded stats retain their type: 0x30000 float, 0x40000 int, 0x800000 skill.</summary>
    public static SkillEffect? Read(uint record, IReadOnlyList<WStateMember> members)
    {
        if (members.Count == 0) return null;
        var w = members[0].Fields;
        if (w.Length == 34 && ReadMovement(record, members, w) is { } movement) return movement;
        if (w.Length == 34 && ReadStatList(record, members, w) is { } listed) return listed;
        if (Read(record, w) is { } vital) return vital;
        if (w.Length != 38) return null;
        float F(int i) => BitConverter.UInt32BitsToSingle(w[i]);
        if (!float.IsFinite(F(30)) || F(30) is <= 0 or > 3600) return null;
        var statList = members.FirstOrDefault(m => m.Id == w[29])?.Native;
        var stats = statList is { Length: > 0 } && statList[0] <= 32 && statList.Length == statList[0] + 1
            ? statList.Skip(1).ToArray() : [];
        var mode = w[3] & 0x1F;
        if (stats.Any(ImplementedStat) && mode is 5 or 6 or 9 or 10 && new[] { 33, 34, 36, 37 }.All(i => float.IsFinite(F(i))))
            return new SkillEffect(record, EffectKind.Modifier, 0, (w[10] & HarmfulFlag) != 0, F(30), 0,
                F(37), F(34), F(36), F(33), w[32])
                { Stats = stats, Multiplicative = (mode & 8) != 0, Type = w[0] };
        // A zero-magnitude marker with a class is an opening/linker. Do not interpret an unknown numeric effect as a marker.
        if (stats.Length == 0 && w[32] != 0 && F(33) == 0 && F(34) == 0 && F(37) == 0)
            return new SkillEffect(record, EffectKind.Opening, 0, (w[10] & HarmfulFlag) != 0, F(30), 0, 0, 0, 0, 0, w[32]) { Type = w[0] };
        return null;
    }

    // Installed movement effects point to a stat list and a matching list of numeric effects with their own values.
    /// <summary>
    /// A parent with a list of stats and one numeric child per stat, like the movement effects but on other stats this server
    /// works (build 172: Ataxia and Fling Sand lower three skill ratings by 10 at rank 1 to 200 at rank 50). Every child adds
    /// (modes 5, 6) or every child multiplies (modes 9, 10); a list mixing them, or naming a stat not worked here, is left out.
    /// </summary>
    private static SkillEffect? ReadStatList(uint record, IReadOnlyList<WStateMember> members, uint[] w)
    {
        uint[] List(uint id) => members.FirstOrDefault(m => m.Id == id)?.Native ?? [];
        static float F(uint value) => BitConverter.UInt32BitsToSingle(value);
        var stats = List(w[29]);
        var entries = List(w[33]);
        if (stats.Length < 2 || stats[0] != stats.Length - 1 || entries.Length != stats.Length || entries[0] != stats[0] ||
            !stats[1..].All(ImplementedStat) || F(w[30]) is not (> 0 and <= 3600)) return null;
        var scales = new List<StatScale>();
        bool? multiplicative = null;
        for (var i = 1; i < stats.Length; i++)
        {
            var fields = members.FirstOrDefault(m => m.Id == entries[i] && m.Package == 0x15E)?.Fields;
            if (fields is not { Length: 38 } || (fields[3] & 0x1F) is not (5 or 6 or 9 or 10) ||
                !List(fields[29]).SequenceEqual(new uint[] { 1, stats[i] })) return null;
            var times = (fields[3] & 8) != 0;
            if (multiplicative is { } kind && kind != times) return null;
            multiplicative = times;
            var (lowLevel, lowValue, highLevel, highValue) = (F(fields[37]), F(fields[34]), F(fields[36]), F(fields[33]));
            if (!(lowLevel >= 0 && lowLevel <= highLevel && highLevel <= 10_000 && float.IsFinite(lowValue) && float.IsFinite(highValue) &&
                  Math.Abs(lowValue) <= 10_000 && Math.Abs(highValue) <= 10_000)) return null;
            scales.Add(new StatScale(stats[i], lowLevel, lowValue, highLevel, highValue));
        }
        return new SkillEffect(record, w[32] == StunClass ? EffectKind.Stun : EffectKind.Modifier, 0,
            (w[10] & HarmfulFlag) != 0, F(w[30]), 0, 0, 0, 0, 0, w[32])
            { Stats = stats[1..], Multiplicative = multiplicative == true, Scales = scales.ToArray(), Type = w[0] };
    }

    /// <summary>A multiplier of a stat the effects scale (1 with none): Weapon_Speed, VigorCost or ArmorLevel (build 172).</summary>
    public static double Factor(IEnumerable<ActiveEffect> effects, uint stat, double low = 0.2, double high = 5) =>
        Math.Clamp(Modify(effects, stat, 1), low, high);

    // The parent sets the duration and class. A child uses the same pair layout as a standalone numeric modifier.
    private static SkillEffect? ReadMovement(uint record, IReadOnlyList<WStateMember> members, uint[] w)
    {
        uint[] List(uint id) => members.FirstOrDefault(m => m.Id == id)?.Native ?? [];
        static float F(uint value) => BitConverter.UInt32BitsToSingle(value);
        var stats = List(w[29]);
        var entries = List(w[33]);
        if (stats.Length is < 3 or > 4 || stats[0] != stats.Length - 1 || entries.Length != stats.Length ||
            entries[0] != stats[0] || stats[1] != Velocity || stats[2] != Acceleration ||
            stats.Length == 4 && stats[3] != CombatAnimation || F(w[30]) is not (> 0 and <= 3600)) return null;
        var scales = new List<StatScale>();
        for (var i = 1; i < stats.Length; i++)
        {
            var fields = members.FirstOrDefault(m => m.Id == entries[i] && m.Package == 0x15E)?.Fields;
            if (fields is not { Length: 38 } || (fields[3] & 0x1F) is not (9 or 10) ||
                !List(fields[29]).SequenceEqual(new uint[] { 1, stats[i] })) return null;
            var lowLevel = F(fields[37]);
            var lowValue = F(fields[34]);
            var highLevel = F(fields[36]);
            var highValue = F(fields[33]);
            if (!(lowLevel >= 0 && lowLevel <= highLevel && highLevel <= 10_000 &&
                  lowValue is >= 0 and <= 4 && highValue is >= 0 and <= 4)) return null;
            scales.Add(new StatScale(stats[i], lowLevel, lowValue, highLevel, highValue));
        }
        return new SkillEffect(record, w[32] == StunClass ? EffectKind.Stun : EffectKind.Modifier, 0,
            (w[10] & HarmfulFlag) != 0, F(w[30]), 0, 0, 0, 0, 0, w[32])
            { Stats = stats[1..], Multiplicative = true, Scales = scales.ToArray(), Type = w[0] };
    }

    public static double Modify(IEnumerable<ActiveEffect> effects, uint stat, double value)
    {
        var additive = 0.0;
        var multiplier = 1.0;
        foreach (var active in effects)
        {
            var effect = active.Effect;
            if (!effect.Stats.Contains(stat)) continue;
            var scale = effect.Scales.FirstOrDefault(s => s.Stat == stat);
            var magnitude = scale is null ? active.Magnitude : ValueAt(active.Rank, scale.LowLevel, scale.LowValue, scale.HighLevel, scale.HighValue);
            if (effect.Multiplicative) multiplier *= magnitude;
            else additive += magnitude;
        }
        return Math.Clamp((value + additive) * multiplier, 0, 1_000_000);
    }

    public static float MovementScale(List<ActiveEffect> effects, uint stat) =>
        effects.Count == 0 ? 1 : (float)Math.Clamp(Modify(effects, stat, 1), 0, 2);

    /// <summary>Damage multiplier from <c>Combat_DamageMod</c> (0x301F5) buffs and weakening curses (0.25x..5x).</summary>
    public static double DamageFactor(IEnumerable<ActiveEffect> effects) =>
        Math.Clamp(Modify(effects, 0x301F5, 1.0), 0.25, 5.0);

    /// <summary>Incoming damage multiplier on a creature from <c>NaturalArmor</c> (0x40125) curses or buffs (up to 2x).</summary>
    public static double VulnerabilityFactor(IEnumerable<ActiveEffect> effects) =>
        100.0 / Math.Clamp(Modify(effects, 0x40125, 100) * Factor(effects, ArmorLevel, 0.25, 4), 50, 200);

    /// <summary>The records a skill's list member names: its raw words <c>[count][member ids]</c>, each member a reference.</summary>
    public static uint[] ListRecords(IReadOnlyList<WStateMember> members, uint listMember)
    {
        var list = members.FirstOrDefault(m => m.Id == listMember);
        if (list?.Native is not { Length: > 0 } raw || raw[0] > 64 || raw.Length < 1 + raw[0]) return [];
        return raw.Skip(1).Take((int)raw[0]).Select(id => members.FirstOrDefault(m => m.Id == id))
            .Where(m => m is { IsReference: true }).Select(m => m!.Extra).ToArray();
    }
}

/// <summary>Kingsland's rule against chained stuns on players (CreatureAfflictions.cs): at most 4 seconds, then 6 seconds of immunity.</summary>
internal static class StunRule
{
    public const float Max = 4f, Immunity = 6f;
    /// <summary>What a stun of <paramref name="requested"/> seconds becomes at <paramref name="now"/> for a player immune until <paramref name="immuneUntil"/>.</summary>
    public static float Seconds(float now, float immuneUntil, float requested) => now < immuneUntil ? 0 : Math.Clamp(requested, 0, Max);
}
