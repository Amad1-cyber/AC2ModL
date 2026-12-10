using AC2RE.Definitions;

namespace MODAC2.Server;

internal enum CraftKind { Create, Dye, Enhance, Boost, Purify, Distill, Mine, Gamble, Quest }

internal sealed record CraftOperation(CraftKind Kind)
{
    internal static readonly CraftOperation Create = new(CraftKind.Create);
    internal Dictionary<uint, float>? Colours { get; init; }
    internal CraftItemEffect? Improvement { get; init; }
    internal SkillEffect[] Fortunes { get; init; } = [];
    internal uint Material { get; init; }
    internal uint MaximumLevel { get; init; } = uint.MaxValue;
    internal bool KeepsFirstIngredient => Kind is CraftKind.Dye or CraftKind.Enhance or CraftKind.Boost;

    /// <summary>The seconds of an improvement that lasts for good (the Legions data's -1): ten years.</summary>
    internal const float Lasting = 315_360_000f;

    /// <summary>
    /// The class name of the effect a recipe refers to. The 2002 data's effects are script records (0x70) numbered by their class;
    /// the Legions data's item effects are records of their own (0x6F), whose class is their first member's.
    /// </summary>
    internal static string EffectClass(DatReader portal, Dictionary<uint, string> classes, WStateMember? reference)
    {
        if (reference is not { IsReference: true }) return "";
        if (reference.Extra >> 24 != 0x6F) return classes.GetValueOrDefault(reference.Extra & 0xFFFF, "");
        return portal.contains(new DataId(reference.Extra)) && WState.Read(portal.readFileBytes(new DataId(reference.Extra))) is { Count: > 0 } effect
            ? classes.GetValueOrDefault(effect[0].Package, "") : "";
    }

    /// <summary>The stat an item effect changes: the first of its list of stats, word 29 in the 2002 data and word 30 in the Legions data.</summary>
    internal static uint EffectStat(List<WStateMember> effect)
    {
        var words = effect[0].Fields;
        foreach (var index in new[] { 29, 30 })
            if (index < words.Length && effect.FirstOrDefault(n => n.Id == words[index])?.Native is { Length: >= 2 } list && list[1] != 0) return list[1];
        return 0;
    }

    internal static CraftKind KindOf(string name) => name switch
    {
        _ when name.StartsWith("Rcp_Dye", StringComparison.Ordinal) => CraftKind.Dye,
        _ when name.StartsWith("Rcp_Enhance", StringComparison.Ordinal) => CraftKind.Enhance,
        _ when name.StartsWith("Rcp_Boost", StringComparison.Ordinal) => CraftKind.Boost,
        _ when name.EndsWith("Purification", StringComparison.Ordinal) => CraftKind.Purify,
        _ when name.EndsWith("Distillation", StringComparison.Ordinal) => CraftKind.Distill,
        _ when name.StartsWith("Rcp_Mine", StringComparison.Ordinal) || name == "Rcp_TestMineExtract" => CraftKind.Mine,
        _ when name.StartsWith("Rcp_FickleFate", StringComparison.Ordinal) => CraftKind.Gamble,
        _ when name.StartsWith("Rcp_Quest", StringComparison.Ordinal) => CraftKind.Quest,
        _ => CraftKind.Create,
    };

    internal static CraftOperation? Read(DatReader portal, CraftKind kind, uint[] root, WStateMember[][] outcomes,
        Dictionary<uint, WStateMember> nodes, Dictionary<uint, string>? classes = null)
    {
        if (kind == CraftKind.Create) return Create;
        var operation = new CraftOperation(kind);
        switch (kind)
        {
            case CraftKind.Dye:
                var colours = outcomes.FirstOrDefault(actions => actions.Any(a => a.Package == 0x13B))?
                    .Where(a => a is { Package: 0x13B, Fields.Length: 3 })
                    .ToDictionary(a => a.Fields[0], a => BitConverter.UInt32BitsToSingle(a.Fields[2]));
                return colours is { Count: > 0 } ? operation with { Colours = colours } : null;
            case CraftKind.Enhance or CraftKind.Boost:
                // The 2002 data marks the improving effect with kind 1. The Legions data does not: there it is the item effect of
                // the first outcome that does not also damage the item (an Eff_Nerf... effect); its effects are records of their
                // own family (0x6F), and one that lasts for good has -1 for its seconds.
                bool Harms(WStateMember a) => EffectClass(portal, classes!, nodes.GetValueOrDefault(a.Fields[3])).Contains("Nerf");
                var effects = outcomes.Select(actions => actions.Where(a => a is { Package: 0x141, Fields.Length: 5 }).ToArray()).ToArray();
                var applied = classes is null ? effects.SelectMany(a => a).FirstOrDefault(a => a.Fields[4] == 1)
                    : effects.FirstOrDefault(a => a.Length > 0 && !a.Any(Harms))?[0];
                if (applied is null || EffectOf(nodes.GetValueOrDefault(applied.Fields[3])) is not { } effect) return null;
                var stat = EffectStat(effect);
                var magnitude = BitConverter.UInt32BitsToSingle(applied.Fields[2]);
                var seconds = BitConverter.UInt32BitsToSingle(applied.Fields[1]);
                if (seconds == -1f) seconds = Lasting;
                return stat != 0 && magnitude is > 0 and <= 100 && seconds is > 0 and <= 604800 or Lasting
                    ? operation with { Improvement = new CraftItemEffect(stat, magnitude, seconds) } : null;
            case CraftKind.Gamble:
                // The wager's outcome is drawn from the installed recipe's player effects.
                var fortunes = outcomes.SelectMany(a => a).Where(a => a is { Package: 0x143, Fields.Length: 2 })
                    .Select(a => nodes.GetValueOrDefault(a.Fields[1])).OfType<WStateMember>().DistinctBy(n => n.Extra)
                    .Select(n => EffectOf(n) is { } words ? SkillEffect.Read(n.Extra, words) : null)
                    .OfType<SkillEffect>().Where(e => e.Kind != EffectKind.Opening).ToArray();
                return operation with { Fortunes = fortunes, MaximumLevel = root[6] };
            case CraftKind.Mine:
                return operation with { Material = root[0] switch
                {
                    303 => 0x10010000u, 304 => 0x10020000u, 305 => 0x10030000u, 306 => 0x50010000u,
                    307 => 0x10040000u, 308 => 0x10050000u, 318 => 0x10020000u, _ => 0u,
                } };
            default:
                return operation;
        }

        List<WStateMember>? EffectOf(WStateMember? reference) =>
            reference is { IsReference: true } && portal.contains(new DataId(reference.Extra)) &&
            WState.Read(portal.readFileBytes(new DataId(reference.Extra))) is { Count: > 0 } effect && effect[0].Fields.Length >= 30
                ? effect : null;
    }
}

internal sealed record CraftItemEffect(uint Stat, float Magnitude, float Seconds);
internal sealed record CraftItemBonus(float Magnitude, DateTimeOffset ExpiresAt)
{
    /// <summary>
    /// The longer-lived bonus this one was laid over (the Legions data: a lasting enhancement under a quarter-hour improvement),
    /// which the item returns to when this one ends.
    /// </summary>
    public CraftItemBonus? Under { get; init; }

    /// <summary>The bonus in force now: this one until it ends, then the one under it; null when both have ended.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CraftItemBonus? Current => ExpiresAt > DateTimeOffset.UtcNow ? this : Under?.Current;

    /// <summary>This bonus laid over the one in force: the old one is kept under it when it outlasts the new one.</summary>
    public static CraftItemBonus Over(CraftItemBonus? old, float magnitude, DateTimeOffset expiresAt) =>
        new(magnitude, expiresAt) { Under = old?.Current is { } current && current.ExpiresAt > expiresAt ? current with { Under = null } : null };
}
