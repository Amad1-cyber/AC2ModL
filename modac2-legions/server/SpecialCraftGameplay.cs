using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    internal static bool FitsCraftClass(SavedItem item, uint equipmentClass) => equipmentClass switch
    {
        0xE3E => (item.Mask & BodyArmourSlots) != 0,
        0xFEF => IsShield(item),
        0x1049 => item.Implement != 0 && (item.Mask & 0x40) != 0 && !IsShield(item),
        _ => false,
    };

    private string ApplyCraftFortune(Connection client, SavedCharacter who, CraftRecipe recipe)
    {
        var outcomes = recipe.Operation.Fortunes;
        if (outcomes.Length == 0) return $"{recipe.Name}: your wager brought no effect.";
        var fortune = outcomes[Random.Shared.Next(outcomes.Length)];
        var rank = (float)who.Level;
        var change = fortune.ChangeAt(rank);
        switch (fortune.Kind)
        {
            case EffectKind.InstantVital:
                if (change >= 0)
                {
                    var restored = Restore(who, fortune.Vital, (uint)change);
                    return $"{recipe.Name} restored {restored} {(fortune.Vital == 1 ? "health" : "vigor")}.";
                }
                var loss = Told(fortune.Vital, (uint)-change, who.Level);
                if (fortune.Vital == 1) who.Health -= Math.Min(who.Health - 1, loss);
                else who.Vigor -= Math.Min(who.Vigor, loss);
                return $"{recipe.Name} drains some {(fortune.Vital == 1 ? "health" : "vigor")}.";
            case EffectKind.Stun:
                client.StunnedUntil = Math.Max(client.StunnedUntil, Elapsed + fortune.Duration);
                return $"{recipe.Name} stuns you for {fortune.Duration:0} seconds.";
            default:
                client.Effects.RemoveAll(e => e.Source.StartsWith("Fickle Fate", StringComparison.Ordinal));
                client.Effects.Add(new ActiveEffect
                {
                    Effect = fortune, Source = recipe.Name, Change = change, Magnitude = fortune.At(rank), Caster = who.Id,
                    EndsAt = Elapsed + fortune.Duration, NextTick = Elapsed + fortune.Tick,
                });
                return $"{recipe.Name} affects you for {fortune.Duration:0} seconds.";
        }
    }

    private ErrorType UseMiningRecipe(Connection client, CraftRecipe recipe)
    {
        if (client.Playing is not { Health: > 0 } player || _world is null) return ErrorType.Craft_NoCrafter;
        var here = Position(player);
        var material = recipe.Operation.Material;
        var mine = _world.Population.Mines
            .Where(client.Visible.Contains)
            .Select(id => _world.Population.Actors.GetValueOrDefault(id)).OfType<WorldActor>()
            .Where(a => MineKindOf(a) is { } kind && (kind.Mineral == material ||
                material == 0x50010000 && (kind.Mineral & 0xF0000000) == 0x50000000))
            .Where(a => WorldPopulation.Distance(here, a.At) <= MineReach)
            .OrderByDescending(a => a.Id == client.ClientSelection)
            .ThenBy(a => WorldPopulation.Distance(here, a.At)).FirstOrDefault();
        if (mine is null)
        {
            client.Send(Script2002.Chat($"Stand by a gathering site for {MaterialName(material)} to use {recipe.Name}.", 8));
            return ErrorType.Craft_WrongTarget;
        }
        if (client.MiningStone != 0 || client.ChopDoneAt > 0) return ErrorType.Craft_ActionsLocked;
        UseMine(client, mine);
        return client.MiningStone == mine.Id ? 0 : ErrorType.Craft_ActionFailed;
    }
}
