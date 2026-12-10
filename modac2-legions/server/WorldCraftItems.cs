namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private readonly Dictionary<ulong, (WorldActor Actor, float AvailableAt)> _craftGround = new();

    private bool PickupCraftItem(Connection client, ulong id)
    {
        if (!_craftGround.TryGetValue(id, out var state) || state.AvailableAt != 0 || state.Actor.CraftGroundItem is not { } template) return false;
        if (client.Playing is not { Health: > 0 } who || !client.Visible.Contains(id) || WorldPopulation.Distance(Position(who), state.Actor.At) > 4)
        { client.Send(Script2002.Chat("Move within four metres of the item while alive.")); return true; }
        if (who.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity)
        { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
        var item = CorpseItem(template, 0);
        item.Id = NextCharacterItemId(who);
        who.Items.Add(item);
        try { _characters.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            who.Items.Remove(item);
            client.Send(Script2002.Chat("The item could not be saved. Try again."));
            return true;
        }
        _craftGround[id] = (state.Actor, Elapsed + ChestRefillMinutes * 60);
        RemoveEventCreature(id);
        state.Actor.Instance = state.Actor.Instance == ushort.MaxValue ? (ushort)1 : (ushort)(state.Actor.Instance + 1);
        client.Send(Script2002.Item(who, item));
        client.Send(Script2002.Initialize(who));
        client.Send(Script2002.Chat($"Picked up {template.Name}.", 8));
        return true;
    }

    private void RestockCraftItems(float elapsed)
    {
        foreach (var (id, current) in _craftGround.Where(p => p.Value.AvailableAt > 0 && p.Value.AvailableAt <= elapsed).ToArray())
        {
            _craftGround[id] = (current.Actor, 0);
            _world!.Population.Add(current.Actor);
        }
    }
}
