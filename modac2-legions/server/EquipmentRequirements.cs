// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed class EquipmentRequirements
{
    public Dictionary<uint, uint> Stats { get; init; } = new();
    private uint Value(uint key) => Stats.GetValueOrDefault(key);

    public static EquipmentRequirements Read(CBaseQualities quality) => new() { Stats = quality.ints?
        .Where(p => (uint)p.Key is >= 700 and <= 708 && p.Value > 0)
        .ToDictionary(p => (uint)p.Key, p => (uint)p.Value) ?? new() };

    public string? Refusal(SavedCharacter who)
    {
        if (who.Level < PlayerProgression.Reachable(Value(700))) return $"This item requires level {PlayerProgression.Reachable(Value(700))}.";
        if (Value(701) != 0 && who.Level > Value(701)) return $"This item requires level {Value(701)} or below.";
        if (Value(708) != 0 && (Value(708) & (uint)who.Species) == 0) return "Your species cannot use this item.";
        foreach (var (skillKey, rankKey) in new[] { (702u, 704u), (703u, 705u) })
            if (Value(skillKey) is var skill and not 0 &&
                (who.UntrainingSkill == skill || who.Skills.GetValueOrDefault(skill) < Math.Max(1, Value(rankKey))))
                return $"This item requires skill 0x{skill:X} at rank {Math.Max(1, Value(rankKey))}.";
        foreach (var key in new[] { 706u, 707u })
            if (Value(key) is var skill and not 0 && who.Skills.ContainsKey(skill))
                return $"This item cannot be used with skill 0x{skill:X}.";
        return null;
    }
}
