// SPDX-License-Identifier: AGPL-3.0-only
// The Sell request and result call follow Pyrealium's recovered inventory sell profile.
namespace MODAC2.Server;

internal readonly record struct SellRequest(ulong Owner, ulong Item, uint Ordinal, uint Quantity)
{
    public static bool TryRead(byte[] bytes, out SellRequest request)
    {
        request = default;
        if (bytes.Length != 40) return false;
        uint Word(int offset) => BitConverter.ToUInt32(bytes, offset);
        var owner = BitConverter.ToUInt64(bytes, 4);
        var item = BitConverter.ToUInt64(bytes, 32);
        var ordinal = Word(16); var quantity = Word(24);
        if (Word(0) != 2 || Word(12) != 1 || Word(20) != 1 || Word(28) != 2 ||
            ordinal >= Backpack.Capacity || quantity != 1 || owner is 0 or ulong.MaxValue ||
            item is 0 or ulong.MaxValue || owner == item) return false;
        request = new SellRequest(owner, item, ordinal, quantity);
        return true;
    }
}

internal sealed partial class GameServer
{
    // What a vendor pays: SaleRules.cs (build 174; before, 3 gold for any piece of equipment).
    private Dictionary<uint, double>? _lowestAsk;

    /// <summary>The lowest price any vendor asks for an item of this entity (null: no vendor sells it).</summary>
    private double? LowestAsk(uint entity)
    {
        if (_world is null) return null;
        _lowestAsk ??= _world.Population.Actors.Values.Where(a => a.IsNpc).SelectMany(a => a.StoreOffers)
            .Where(o => o.Price >= 1 && double.IsFinite(o.Price))
            .Select(o => (Entity: _world.Population.ItemTemplates.TryGetValue(o.Definition, out var t) ? t.Entity : o.Definition, o.Price))
            .GroupBy(o => o.Entity).ToDictionary(g => g.Key, g => g.Min(o => o.Price));
        return _lowestAsk.TryGetValue(entity, out var price) ? price : null;
    }

    /// <summary>The gold (pyreals) a vendor pays for one item (SaleRules.cs).</summary>
    internal uint SalePrice(SavedItem item) =>
        SaleRules.Price(null, LowestAsk(item.Entity), (item.Mask & Apparel.AllSlots) != 0, item.LootGrade, TreasureCatalog.MaximumGrade);

    private bool OpenNpcShop(Connection client, WorldActor actor)
    {
        if (actor.StoreOffers.Count == 0) return false;
        client.ShopActor = actor.Id;
        client.ShopExpiresAt = Elapsed + 120;
        if (_npcLife.VendorGreetings.Length > 0 && client.Playing is { } character)
            client.Send(Script2002.Chat($"{actor.Name} says, \"{NpcLifeContent.Fill(_npcLife.VendorGreetings[Random.Shared.Next(_npcLife.VendorGreetings.Length)], character.Name, actor.Name, TownOf(actor.At))}\"", 0x10));
        client.Send(Script2002.Chat($"{actor.Name} has {actor.StoreOffers.Count} item(s) for sale, shown in the window: take one to buy it, drag one of " +
                                    "yours into it (or onto your money bag) to sell it. @shop lists them all with their prices, @buy N buys one.", 8));
        OpenShopWindow(client, actor); // the stock in the square loot window (ShopWindowGameplay.cs, 0.4.74)
        return true;
    }

    private bool HandleShopCommand(Connection client, string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || !(parts[0].Equals("@shop", StringComparison.OrdinalIgnoreCase) ||
                                   parts[0].Equals("@buy", StringComparison.OrdinalIgnoreCase))) return false;
        if (!TryCurrentShop(client, out var character, out var merchant))
        { client.Send(Script2002.Chat("Double-click a vendor next to you first (@npcs Vendor finds one).")); return true; }

        if (parts[0].Equals("@shop", StringComparison.OrdinalIgnoreCase))
        {
            const int offersPerPage = 6;
            var page = parts.Length > 1 && int.TryParse(parts[1], out var requested) ? Math.Max(1, requested) : 1;
            var startLong = ((long)page - 1) * offersPerPage;
            if (parts.Length > 2 || startLong >= merchant.StoreOffers.Count)
            { client.Send(Script2002.Chat("Use @shop or @shop 2 to browse the stock.")); return true; }
            var start = (int)startLong;
            var offers = merchant.StoreOffers.Skip(start).Take(offersPerPage).Select((offer, offset) =>
                $"{start + offset + 1}. {offer.Name} — {offer.Price:0.##} gold" +
                (offer.Remaining == uint.MaxValue ? "" : $" ({offer.Remaining} in stock)"));
            var suffix = start + offersPerPage < merchant.StoreOffers.Count ? $" Say @shop {page + 1} for more." : "";
            client.Send(Script2002.Chat(string.Join(" | ", offers) + suffix, 8));
            return true;
        }

        if (parts.Length != 2 || !int.TryParse(parts[1], out var selected) || selected < 1 || selected > merchant.StoreOffers.Count)
        { client.Send(Script2002.Chat("Choose a numbered offer with @buy N.")); return true; }
        var entry = merchant.StoreOffers[selected - 1];
        if (entry.Remaining == 0) { client.Send(Script2002.Chat("That offer is sold out until the next server restock.")); return true; }
        if (!_world!.Population.ItemTemplates.TryGetValue(entry.Definition, out var template) ||
            !double.IsFinite(entry.Price) || entry.Price < 1 || entry.Price > uint.MaxValue)
        { client.Send(Script2002.Chat("That stock item is not supported by the server.")); return true; }
        if (character.Health == 0 || character.Items.Count(item => item.Equipped == 0) >= Backpack.Capacity)
        { client.Send(Script2002.Chat("You must be alive and have backpack space to buy this item.")); return true; }
        if (client.Attacking || _world.Population.Actors.Values.Any(actor => actor.IsCreature && actor.Health > 0 && actor.Attacker == character.Id))
        { client.Send(Script2002.Chat("Leave combat before buying items.")); return true; }

        var price = (uint)Math.Ceiling(entry.Price);
        if (character.Gold < price)
        { client.Send(Script2002.Chat($"You need {price} gold to buy {entry.Name}.")); return true; }
        var item = new SavedItem {
            Id = NextCharacterItemId(character), Entity = template.Entity, Visual = template.Visual,
            Implement = template.Implement, Mask = template.Mask, Hand = template.Hand, Name = template.Name
        };
        // Everything the definition says (its native name and icon, its slots, its worn look by species), as loot gets it.
        item.TakeDefinitionFrom(template);
        item.Authored = template.Authored; item.Text = template.Text;
        item.Bonded = template.Bonded; // an offer made to be attuned to its buyer (the holy and unholy arms, HolyArmsGameplay.cs)
        character.Gold -= price;
        if (entry.Remaining != uint.MaxValue) merchant.StoreOffers[selected - 1] = entry with { Remaining = entry.Remaining - 1 };
        character.Items.Add(item);
        _characters.Save();
        client.Send(Script2002.Item(character, item));
        RefreshPack(client, character);
        Script2002.SendVitals(client, character);
        client.Send(Script2002.Chat($"Bought {item.Name} for {price} gold.{(item.Bonded ? " It is attuned to you." : "")}", 8));
        ShopReaction(merchant, bought: true); // the vendor's word and bow (ShopWindowGameplay.cs)
        return true;
    }

    private bool TryCurrentShop(Connection client, out SavedCharacter character, out WorldActor merchant)
    {
        character = null!; merchant = null!;
        if (client.Playing is not { Health: > 0 } active || _world is null || client.ShopExpiresAt < Elapsed ||
            !client.Visible.Contains(client.ShopActor) || !_world.Population.Actors.TryGetValue(client.ShopActor, out var actor) ||
            actor.StoreOffers.Count == 0 || WorldPopulation.Distance(Position(active), actor.At) > 4) return false;
        character = active; merchant = actor;
        return true;
    }

    private void SellInventoryItem(Connection client, SellRequest request)
    {
        if (client.Playing is not { } character || request.Owner != character.Id || character.Health == 0)
        { client.Send(Script2002.Chat("You must be alive to sell an item from your own backpack.")); return; }
        if (client.Attacking || _world?.Population.Actors.Values.Any(actor => actor.IsCreature && actor.Health > 0 && actor.Attacker == character.Id) == true)
        { client.Send(Script2002.Chat("Leave combat before selling items.")); return; }

        var bag = character.Items.Where(item => item.Equipped == 0).ToArray();
        if (request.Ordinal >= bag.Length || bag[request.Ordinal].Id != request.Item || request.Quantity != 1)
        { client.Send(Script2002.Chat("The item changed before it could be sold.")); return; }
        var item = bag[request.Ordinal];
        // Attuned gear and quest items are not sold, as the shop window refuses them (0.5.2 build 157; before, the money bag's buyback
        // took an attuned starting weapon or the Hollow Crown for 3 gold).
        if (item.Bonded || item.Quest != 0)
        { client.Send(Script2002.Chat(item.Quest != 0 ? "Quest items cannot be sold." : $"{item.Name} is attuned to you and cannot be sold.")); return; }
        // Heads, body parts and trophies sell too (BodyPartsGameplay.cs, 0.4.73), at their own price.
        var partPrice = PartPrice(item);
        if (partPrice == 0 && ((_world?.Population.TradeableItems.Contains(item.Entity) != true && item.CraftedRecipe == 0) || item.Mask == 0))
        { client.Send(Script2002.Chat("This item is not supported by the server's equipment buyback.")); return; }
        var paid = partPrice > 0 ? partPrice * (uint)Math.Max(1, item.Quantity) : SalePrice(item);
        if (character.Gold > uint.MaxValue - paid)
        { client.Send(Script2002.Chat("Your gold pouch is full.")); return; }

        character.Items.Remove(item);
        character.Gold += paid;
        _characters.Save();
        client.Send(DestroyObject(item.Id, item.InstanceFor(character)));
        client.Send(Script2002.SaleResult(character.Id, request.Ordinal));
        RefreshPack(client, character);
        Script2002.SendVitals(client, character);
        client.Send(Script2002.Chat($"Sold {item.Name} for {paid} gold.", 8));
        if (OpenVendor(client) is { } buyer) ShopReaction(buyer, bought: false); // the vendor's word and nod (ShopWindowGameplay.cs)
    }
}
