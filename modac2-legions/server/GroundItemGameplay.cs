// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private readonly Dictionary<ulong, (SavedCharacter Owner, SavedGroundItem Drop)> _groundItems = new();

    private void RestoreGroundItems()
    {
        if (_world is null) return;
        foreach (var who in _characters.All)
            foreach (var drop in who.GroundItems)
            {
                if (drop.Position is null || !_world.Population.ItemTemplates.TryGetValue(drop.Item.Entity, out var template) ||
                    _world.Population.Actors.ContainsKey(drop.Item.Id) || _characters.All.Any(c => c.Items.Any(i => i.Id == drop.Item.Id))) continue;
                // An armoury piece (0.4.77) keeps its fitted definition (its human-only worn table and its icon), not its base item's.
                if (ArmouryOf(drop.Item) is { } armoury && _world.Population.ItemTemplates.TryGetValue(armoury.Template, out var fitted)) template = fitted;
                drop.Item.TakeDefinitionFrom(template);
                if (drop.Item.CraftedRecipe != 0) drop.Item.NativeName = null;
                PlaceGroundItem(who, drop);
            }
    }

    private void PlaceGroundItem(SavedCharacter owner, SavedGroundItem drop)
    {
        var item = drop.Item;
        _groundItems[item.Id] = (owner, drop);
        _world!.Population.Add(new WorldActor { Id = item.Id, Entity = item.Entity, Visual = item.Visual, At = drop.Position,
            SpawnAt = drop.Position, Instance = drop.Instance == 0 ? (ushort)1 : drop.Instance,
            Name = item.Quantity == 1 ? item.Name : $"{item.Quantity} {item.Name}", Type = 0,
            NativeName = item.Quantity == 1 ? item.NativeName : null });
    }

    private void RemoveGroundItems(ulong owner)
    {
        foreach (var id in _groundItems.Where(p => p.Value.Owner.Id == owner).Select(p => p.Key).ToArray())
        { _groundItems.Remove(id); RemoveEventCreature(id); }
    }

    private void DropPackItem(Connection client, PackRequest request)
    {
        var who = client.Playing!;
        void Refuse(string why) { client.Send(request.Reply(error: 1032)); client.Send(Script2002.Chat(why)); }
        if (_world is null || (request.Target != 0 && request.Target != (Position(who).Cell & 0xFFFF0000u)) || // 0: the Legions game names no container for the ground
             request.Destination is not (0 or uint.MaxValue))
        { Refuse("Your drop destination has changed. Try dropping the item again."); return; }
        var bag = who.Items.Where(i => i.Equipped == 0).ToList();
        if (request.Slot >= bag.Count || bag[(int)request.Slot].Id != request.Item)
        { Refuse("Your backpack has changed; try the drop again."); return; }
        var item = bag[(int)request.Slot];
        if (item.Quantity != request.Quantity) { Refuse("Split the stack before dropping part of it."); return; }
        if (item.Quest != 0) { Refuse("Quest items cannot be dropped."); return; }
        // Attuned gear (the starting weapon, the Hollow Crown, a once-only reward) stays its owner's: on the ground anyone could take it
        // (0.5.2 build 157; before, a drop let another player pick it up).
        if (item.Bonded) { Refuse($"{item.Name} is attuned to you and cannot be dropped."); return; }
        if (who.GroundItems.Count >= 128) { Refuse("Pick up some of your dropped items before dropping more."); return; }
        var oldInstance = item.InstanceFor(who);
        var nextInstance = unchecked((ushort)(oldInstance + 1)); if (nextInstance == 0) nextInstance = 1;
        var drop = new SavedGroundItem { Item = item, Position = Position(who), Instance = nextInstance };
        who.Items.Remove(item); who.GroundItems.Add(drop);
        _characters.Save();
        // The native completion removes the original source slot. The object's new lifetime then appears at the player's feet.
        client.Send(request.Reply(item, uint.MaxValue, contain: false));
        client.Send(DestroyObject(item.Id, oldInstance));
        PlaceGroundItem(who, drop);
        foreach (var peer in _clients.Values.Where(c => c.SceneReady)) RefreshScene(peer);
        client.Send(Script2002.Chat($"Dropped {item.Name}. Double-click it in the world to pick it up; other nearby players may also pick it up.", 8));
    }

    private bool PickupGroundItem(Connection client, ulong id)
    {
        if (!_groundItems.TryGetValue(id, out var entry)) return false;
        if (client.Playing is not { Health: > 0 } who || !client.Visible.Contains(id) ||
            WorldPopulation.Distance(Position(who), entry.Drop.Position) > 4)
        { client.Send(Script2002.Chat("Move within four meters of the dropped item while alive.")); return true; }
        if (who.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) { client.Send(Script2002.Chat("Your backpack is full.")); return true; }
        var original = entry.Drop.Item;
        var acquired = new SavedItem { Id = NextCharacterItemId(who), Entity = original.Entity, Visual = original.Visual,
            Implement = original.Implement, Mask = original.Mask, Hand = original.Hand, Name = original.Name, Quantity = original.Quantity,
            CraftedRecipe = original.CraftedRecipe, CraftedBy = original.CraftedBy, CraftQuality = original.CraftQuality, LootGrade = original.LootGrade, Authored = original.Authored, Text = original.Text, ArmourOverride = original.ArmourOverride, ExperienceBonus = original.ExperienceBonus, PartLevel = original.PartLevel, BountyXp = original.BountyXp, DamageLow = original.DamageLow, DamageHigh = original.DamageHigh };
        acquired.TakeDefinitionFrom(original);
        acquired.CopyCraftStateFrom(original);
        // One dropped before build 157 refused attuned gear stays attuned when it is picked up.
        acquired.Bonded = original.Bonded;
        who.Items.Add(acquired); entry.Owner.GroundItems.Remove(entry.Drop);
        _characters.Save();
        _groundItems.Remove(id);
        RemoveEventCreature(id);
        client.Send(Script2002.Item(who, acquired));
        RefreshPack(client, who);
        client.Send(Script2002.Chat($"Picked up {acquired.Name} ({acquired.Quantity}).", 8));
        return true;
    }
}
