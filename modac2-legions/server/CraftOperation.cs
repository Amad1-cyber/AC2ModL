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
        Dictionary<uint, WStateMember> nodes)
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
                var applied = outcomes.SelectMany(a => a).FirstOrDefault(a => a is { Package: 0x141, Fields.Length: 5 } && a.Fields[4] == 1);
                if (applied is null || EffectOf(nodes.GetValueOrDefault(applied.Fields[3])) is not { } effect) return null;
                var stat = effect.FirstOrDefault(n => n.Id == effect[0].Fields[29])?.Native?.ElementAtOrDefault(1) ?? 0;
                var magnitude = BitConverter.UInt32BitsToSingle(applied.Fields[2]);
                var seconds = BitConverter.UInt32BitsToSingle(applied.Fields[1]);
                return stat != 0 && magnitude is > 0 and <= 100 && seconds is > 0 and <= 604800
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
internal sealed record CraftItemBonus(float Magnitude, DateTimeOffset ExpiresAt);
