using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// A skill as the installed 2002 game data defines it. <see cref="Curve"/> is the id of the skill's
/// "Skill Advancement Table" record, read from the skill itself; <see cref="Cap"/> is its highest rank.
/// <see cref="Required"/> are the skills that must be trained first; <see cref="Forbidden"/> the skills it cannot be
/// trained alongside.
/// </summary>
internal sealed record SkillDefinition(uint Id, uint Curve, uint Species, uint Level, uint Credits, uint Cap,
    uint Flags, string Name, uint Behavior, float Range, float Reset, uint Vigor,
    Dictionary<uint, uint> Required, Dictionary<uint, uint> Forbidden)
{
    /// <summary>The skill's description (the text root word 14 names; 837 of the 864 installed skills have one).</summary>
    public string Description { get; init; } = "";

    /// <summary>Whether the description promises bonuses to critical strikes (End Game, Critical Shot, Critical Throw).</summary>
    public bool CriticalStrikes => CriticalHits.MentionsCriticalStrikes(Description);

    /// <summary>The ActiveSkill flags (root word 51 of a 52-word skill): 0x200 no weapon damage, 0x400 harmful, 0x2000 on the user.</summary>
    public uint ActiveFlags { get; init; }

    /// <summary>The effect records the skill puts on its target (root word 45's list) and on its user (word 31's).</summary>
    public uint[] TargetEffects { get; init; } = [];
    public uint[] UserEffects { get; init; } = [];
    public uint[] RequiredEffects { get; init; } = [];
    public uint[] BarringEffects { get; init; } = [];
    /// <summary>The installed script class, rather than a translated display name.</summary>
    public string ScriptName { get; init; } = "";
    public string Profession => ProfessionRules.Family(ScriptName);
    public uint NativeSpecies => ProfessionRules.Species(ScriptName) is var race and not 0 ? race : Species;
    public bool IsProfessionAdept => Profession.Length > 0 && ScriptName.EndsWith(Profession + "Adept", StringComparison.Ordinal);
    public uint ValidTargets { get; init; }
    public float AreaRadius { get; init; }
    /// <summary>Read from the Legions data (client 7160, AC2RE's layout); its effects are read with <see cref="SkillEffect.ReadLegions"/>.</summary>
    public bool Legions { get; init; }

    /// <summary>
    /// A skill of the Legions data. Words, in AC2RE's order: 2 allowed species, 3 minimum character level, 4 the skills it bars,
    /// 6 its parents (the skills to train first, with ranks), 15 the advancement table's record, 17 its highest rank, 19 its
    /// description, 20 its cost in credits, 22 its name, 23 its flags; an ActiveSkill goes on with 25 its behaviour, 26 its vigor,
    /// 28 / 31 the effects it needs / is barred by, 36 / 58 the effects it puts on its user / target, 44 its valid targets,
    /// 65 its attack hooks, 66 its reset time, 69 its range and 70 its flags.
    /// </summary>
    private static SkillDefinition ReadLegions(List<WStateMember> members, uint[] root, uint id, Func<StringInfo?, string> resolve, string scriptName)
    {
        var active = root.Length == 71;
        float Float(int index) => BitConverter.UInt32BitsToSingle(root[index]);
        var name = resolve(WState.Find(members, root[22])?.Text);
        return new SkillDefinition(id, root[15], root[2], root[3], root[20], Math.Max(1, root[17]), root[23],
            name.Length == 0 ? $"Skill {id:X}" : name,
            active ? root[25] : 0,
            active && float.IsFinite(Float(69)) ? Math.Clamp(Float(69), 1, 100) : 1,
            active && float.IsFinite(Float(66)) ? Math.Clamp(Float(66), 0.5f, 120) : 1,
            active ? (uint)Math.Clamp((int)root[26], 0, 1000) : 0,
            WState.HashAt(members, root[6]), WState.HashAt(members, root[4]))
        {
            Legions = true,
            Description = resolve(WState.Find(members, root[19])?.Text),
            ActiveFlags = active ? root[70] : 0,
            ScriptName = scriptName,
            RequiredEffects = active ? SkillEffect.ListRecords(members, root[28]) : [],
            BarringEffects = active ? SkillEffect.ListRecords(members, root[31]) : [],
            ValidTargets = active ? root[44] : 0,
            AreaRadius = active ? LegionsAreaOf(members, root[65]) : 0,
            TargetEffects = active ? SkillEffect.ListRecords(members, root[58]) : [],
            UserEffects = active ? SkillEffect.ListRecords(members, root[36]) : [],
            AttackHooks = active ? LegionsHooksOf(members, root[65]) : []
        };
    }

    /// <summary>
    /// The skill's attack hooks in their order (root word 48's list): what its use shows and does at each step. The game draws a
    /// spell's visual effects (its casting glow, its bolt, the hit, crit or miss effect on the target) from these when the story of
    /// the attack names them (<see cref="GameServer.SpellStory"/>, 0.4.51).
    /// </summary>
    public IReadOnlyList<AttackHookInfo> AttackHooks { get; init; } = [];

    /// <summary>Whether the skill's motion is a spell's (the 2002 behaviours Magic_Weak1..Magic_Strong1, Magic_Auto1..Magic_Summon3, Magic_Res1).</summary>
    public bool IsSpell => IsSpellBehavior(Behavior);
    public static bool IsSpellBehavior(uint behavior) => behavior is >= 0x41000071 and <= 0x41000073 or >= 0x410000B0 and <= 0x410000E1 or 0x410000FE;

    // The skill's own flags (AC2RE's Skill.Flag).
    public bool Untrainable => (Flags & 1) != 0;
    public bool Hidden => (Flags & 2) != 0;
    public bool CannotRaise => (Flags & 4) != 0;
    public bool NotTrainableByPlayer => (Flags & 8) != 0;

    public static SkillDefinition? Read(byte[] bytes, uint expectedId, Func<StringInfo?, string> resolve, string scriptName = "")
    {
        var members = WState.Read(bytes);
        if (members is null || members.Count == 0) return null;
        var root = members[0].Fields;
        // The 2005 Legions data (client 7160) lays a skill out as AC2RE's Skill (24 words: id then 23 fields) and ActiveSkill
        // (71 words: id, 23, 47); AttributeSkill and PerkSkill add a few words (28, 29) after the same 24.
        if (root.Length is 24 or 28 or 29 or 71 && root[0] == expectedId)
            return ReadLegions(members, root, expectedId, resolve, scriptName);
        if (root.Length is not (20 or 52) || root[0] != expectedId) return null;
        float Float(int index) => BitConverter.UInt32BitsToSingle(root[index]);
        var name = resolve(WState.Find(members, root[18])?.Text);
        // Word 6 names a member that points at the advancement table record; word 12 is the highest rank.
        var table = WState.Find(members, root[6]) is { IsReference: true } reference ? reference.Extra : 0;
        return new(expectedId, table, root[1], root[2], root[15], Math.Max(1, root[12]),
            root[19],
            name.Length == 0 ? $"Skill {expectedId:X}" : name,
            root.Length == 52 ? root[21] : 0,
            root.Length == 52 && float.IsFinite(Float(50)) ? Math.Clamp(Float(50), 1, 100) : 1,
            root.Length == 52 && float.IsFinite(Float(49)) ? Math.Clamp(Float(49), 0.5f, 120) : 1,
            root.Length == 52 ? Math.Min(root[46], 1000) : 0,
            WState.HashAt(members, root[5]), WState.HashAt(members, root[3]))
        {
            Description = resolve(WState.Find(members, root[14])?.Text),
            ActiveFlags = root.Length == 52 ? root[51] : 0,
            ScriptName = scriptName,
            RequiredEffects = root.Length == 52 ? SkillEffect.ListRecords(members, root[24]) : [],
            BarringEffects = root.Length == 52 ? SkillEffect.ListRecords(members, root[27]) : [],
            ValidTargets = root.Length == 52 ? root[38] : 0,
            AreaRadius = root.Length == 52 ? AreaOf(members, root[48]) : 0,
            TargetEffects = root.Length == 52 ? SkillEffect.ListRecords(members, root[45]) : [],
            UserEffects = root.Length == 52 ? SkillEffect.ListRecords(members, root[31]) : [],
            AttackHooks = root.Length == 52 ? HooksOf(members, root[48]) : []
        };
    }

    /// <summary>
    /// The attack hooks of a list, in order (a hook that cannot be read keeps its place as a non-damaging one, so the numbers
    /// the story uses still name the right hooks). The 2002 AttackHook is 25 words, its StaticAttackHook 27 and its
    /// LinearAttackHook 33 (their damage words follow); read against AC2RE's AttackHook and the installed spells: word 4 the
    /// missile entity (0x47000306 Fireball's ball, 0x470000BE an arrow), word 11 the target's hit effect (Ease Suffering's is
    /// 0x41000033, AC2RE's Generic_Healing_hit), word 14 the attacker's (Hum_Ma_AutoAttack1's cast is 0x41000023,
    /// Hmn_aa_Cast), word 15 the flags (1 area, 4 projectile, 0x40 non-damaging), word 22 the attacker's miss effect
    /// (0x4100000B, Cast_Fizzle), word 24 the target's critical one.
    /// </summary>
    private static AttackHookInfo[] HooksOf(IReadOnlyList<WStateMember> members, uint listId)
    {
        var list = members.FirstOrDefault(m => m.Id == listId)?.Native;
        if (list is null || list.Length < 1 || list[0] > 32 || list.Length != list[0] + 1) return [];
        return list.Skip(1).Select(id => members.FirstOrDefault(m => m.Id == id)?.Fields is { Length: 25 or 27 or 33 } w
            ? new AttackHookInfo(w[15], w[4], w[11], w[14], w.Length != 25 && (w[15] & 0x40) == 0)
            : new AttackHookInfo(0x40, 0, 0, 0, false)).ToArray();
    }

    /// <summary>
    /// The attack hooks of a Legions skill (client 7160). Its hooks are AC2RE's AttackHook, not the 2002 one: 31 words for the plain
    /// hook, 33 for a LinearAttackHook or StaticAttackHook (their damage words follow) and 35 for a RandomAttackHook. Word 0 the
    /// area radius, 6 the missile entity (Flame Bolt's 0x47000D04), 13 the motion's animation hook the hook fires on, 15 the
    /// target's hit effect, 18 the attacker's, 19 the flags. Read with the 2002 words, every Legions spell lost its bolt and its
    /// hit effect: the flags came from word 15, a hit effect, so Flame Bolt's damage hook read as non-damaging and no missile was
    /// ever made (engine 1.0.9.234, your "magic is not showing full effects for example Flame Bolt").
    /// </summary>
    private static AttackHookInfo[] LegionsHooksOf(IReadOnlyList<WStateMember> members, uint listId)
    {
        var list = members.FirstOrDefault(m => m.Id == listId)?.Native;
        if (list is null || list.Length < 1 || list[0] > 32 || list.Length != list[0] + 1) return [];
        return list.Skip(1).Select(id => members.FirstOrDefault(m => m.Id == id)?.Fields is { Length: 31 or 33 or 35 } w
            ? new AttackHookInfo(w[19], w[6], w[15], w[18], w.Length != 31 && (w[19] & 0x40) == 0, w[13] <= 16 ? w[13] : 0)
            : new AttackHookInfo(0x40, 0, 0, 0, false)).ToArray();
    }

    /// <summary>A Legions skill's area: the largest radius (word 0) of its area hooks (flag 1 in word 19), as <see cref="LegionsHooksOf"/> reads them.</summary>
    private static float LegionsAreaOf(IReadOnlyList<WStateMember> members, uint listId)
    {
        var list = members.FirstOrDefault(m => m.Id == listId)?.Native;
        if (list is null || list.Length < 1 || list[0] > 32 || list.Length != list[0] + 1) return 0;
        return list.Skip(1).Select(id => members.FirstOrDefault(m => m.Id == id)?.Fields)
            .Where(w => w is { Length: 33 or 35 } && (w[19] & 1) != 0)
            .Select(w => BitConverter.UInt32BitsToSingle(w![0]))
            .Where(r => float.IsFinite(r) && r is > 0 and <= 50).DefaultIfEmpty(0).Max();
    }

    private static float AreaOf(IReadOnlyList<WStateMember> members, uint listId)
    {
        var list = members.FirstOrDefault(m => m.Id == listId)?.Native;
        if (list is null || list.Length < 1 || list[0] > 32 || list.Length != list[0] + 1) return 0;
        // 6330 AttackHook: area radius word 0, flags word 15 (the installed 27/33-word subclasses).
        return list.Skip(1).Select(id => members.FirstOrDefault(m => m.Id == id)?.Fields)
            .Where(w => w is { Length: 27 or 33 } && (w[15] & 1) != 0)
            .Select(w => BitConverter.UInt32BitsToSingle(w![0]))
            .Where(r => float.IsFinite(r) && r is > 0 and <= 50).DefaultIfEmpty(0).Max();
    }
}

/// <summary>One attack hook of a skill (<see cref="SkillDefinition.AttackHooks"/>).</summary>
/// <remarks>AnimHook is the caster's motion hook the attack fires on (Legions data only; 0 in the 2002 data, which has none).</remarks>
internal readonly record struct AttackHookInfo(uint Flags, uint Missile, uint TargetEffect, uint AttackerEffect, bool Damaging, uint AnimHook = 0)
{
    /// <summary>A hook that throws a missile (a bolt, an arrow) the game creates and flies to the target itself.</summary>
    public bool Projectile => (Flags & 4) != 0 && Missile != 0;
}

/// <summary>
/// A skill advancement table: the experience a skill must have spent in it to reach each rank (index = rank;
/// rank 1 costs nothing). The tables are records of the installed game data; every skill names one.
/// </summary>
internal sealed record SkillAdvancement(uint Curve, ulong[] Experience)
{
    public uint MaxRank => (uint)Experience.Length - 1;

    /// <summary>The words a native table may take: 1025 ranks of 64 bits and the count (ReadLegions' largest).</summary>
    private const int TableWords = 1 + 2 * 1025;

    /// <summary>Reads a table record; null unless it is a complete, never-decreasing table starting at rank 1 = 0 experience.</summary>
    public static SkillAdvancement? Read(uint id, byte[] bytes)
    {
        // A Legions table of n ranks is 1 + 2n words: the default 256 cut every table past 127 ranks short, and it was refused. Heart
        // of Ice, the Frost and Fire lines and 1,000 others (tables of 151 and 1,001 ranks) could be trained but never raised
        // ("This skill's advancement table is missing", 10 December 2026).
        var members = WState.Read(bytes, TableWords);
        var hash = members?.FirstOrDefault(m => m.Hash is { Count: > 1 })?.Hash;
        if (hash is null) return members is null ? null : ReadLegions(id, members);
        var max = hash.Keys.Max();
        if (max is < 2 or > 1024) return null;
        var table = new ulong[max + 1];
        for (uint rank = 1; rank <= max; rank++)
        {
            if (!hash.TryGetValue(rank, out var experience)) return null;
            table[rank] = experience;
            if (rank > 1 && table[rank] < table[rank - 1]) return null;
        }
        return table[1] == 0 ? new SkillAdvancement(id, table) : null;
    }

    /// <summary>
    /// The Legions data's table: a native array <c>[n][lo hi]...</c> of n 64-bit experience totals, index = rank (0 and 1 cost nothing).
    /// </summary>
    private static SkillAdvancement? ReadLegions(uint id, List<WStateMember> members)
    {
        var raw = members.Select(m => m.Native).FirstOrDefault(n => n is { Length: > 5 } && n[0] is >= 3 and <= 1025 && n.Length == 1 + 2 * (int)n[0]);
        if (raw is null) return null;
        var table = new ulong[raw[0]];
        for (var rank = 0; rank < table.Length; rank++)
        {
            table[rank] = raw[1 + 2 * rank] | (ulong)raw[2 + 2 * rank] << 32;
            if (rank > 0 && table[rank] < table[rank - 1]) return null;
        }
        // Some tables start at rank 0 (index 0 is 0, the untrained skill) and charge for rank 1: the 1,001-rank Health, Vigor and Focus
        // Increase, Bonus Damage Pool and Heroic Mastery tables, and the 11-rank one of the 242 Hero skills (Armor Force, Fickle Fate,
        // Health Burst...). This world trains every skill at rank 1, so such a table is read from there: each rank costs what it costs
        // past rank 1, and an untrained skill refunds only what was spent on it. Refused until engine 1.0.9.234: none could be raised.
        if (table[0] == 0 && table[1] != 0)
        {
            var first = table[1];
            for (var rank = 1; rank < table.Length; rank++) table[rank] -= first;
        }
        return table[1] == 0 ? new SkillAdvancement(id, table) : null;
    }

    /// <summary>The highest rank (not above <paramref name="cap"/>) that <paramref name="spent"/> experience pays for; at least 1.</summary>
    public uint RankFor(ulong spent, uint cap)
    {
        var limit = Math.Min(cap, MaxRank);
        uint rank = 1;
        while (rank < limit && spent >= Experience[rank + 1]) rank++;
        return rank;
    }

    /// <summary>The experience spent on a skill that has exactly this rank.</summary>
    public ulong SpentAt(uint rank) => Experience[Math.Clamp(rank, 1u, MaxRank)];

    /// <summary>What it costs, from <paramref name="spent"/> experience, to reach the next rank; null at the highest rank.</summary>
    public ulong? CostToRaise(ulong spent, uint cap)
    {
        var next = RankFor(spent, cap) + 1;
        if (next > Math.Min(cap, MaxRank)) return null;
        return Experience[next] - spent;
    }
}
