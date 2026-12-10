// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// A vendor's shop window (0.4.74, your "add to vendors, when shopping a dialog window appears of box square enable buying with
/// pyreals or selling for pyreals, of a temporary salesmanship, sighting icons of the items, weapons and armors"). The 2002 game has
/// no vendor window (its vendor plumbing, WM_Vendor and CVendorSystem, has no screen of its own), so a double-clicked vendor's stock
/// opens in the game's square loot window, the one corpses use, each offer with its icon and price:
/// <list type="bullet">
/// <item>taking an item (dragging it to the pack, or double-clicking it) buys it for its price in pyreals; a fresh one takes its
/// place while the stock lasts;</item>
/// <item>an item dragged from the pack into the window is sold for pyreals (half what the vendor asks for one, else the equipment
/// buyback); attuned and quest items cannot be sold. Dragging one onto the money bag sells it as before.</item>
/// </list>
/// Its first four places hold its titles, Shop, Buy, Sell and Trade (<see cref="ShopTitles"/>); weapons and armour come next, then the
/// rest, each named with its price ("Holy Sapling Bow - Price: 5"). The window holds <see cref="ShopWindowSize"/> in all (as many as a
/// corpse's window), so 28 wares; @shop and @buy N still reach every offer. It closes when its buyer walks away or travels.
/// </summary>
internal sealed partial class GameServer
{
    internal const int ShopWindowSize = 32;
    private const float ShopWindowReach = 8;
    private ulong _nextShopItem = 0x8193000000000000UL;

    /// <summary>Weapons first, armour and clothing next, then everything else.</summary>
    private static int ShopRank(SavedItem item) => (item.Mask & 0xC0) != 0 ? 0 : (item.Mask & Apparel.AllSlots) != 0 ? 1 : 2;

    /// <summary>
    /// The window's titles (your "add to shops read title "Shop" "Buy" "Sell" "Trade"", then "extend the shop menu and add a quote in
    /// it, and directions on how to buy or sell", 0.4.74). The 2002 loot window has no title line of its own, so its first five places
    /// hold them, before the wares: each is drawn with one of the game's own icons (a coin pouch, gold, red and purple scrolls, a
    /// sealed letter) and named by its title and what to do, which the game shows when the pointer rests on it; the fifth is the
    /// vendor's own word (content/npc-life.json "shopQuotes"). Examining one shows its directions in full (Sell: what the vendor pays
    /// for each thing in the pack); double-clicking one says them in the chat; taking one is refused. They are kept in the window's
    /// list with a negative offer (-1 for the first).
    /// </summary>
    private static readonly (string Title, uint Icon, string Directions)[] ShopTitles =
    [
        ("Shop", 0x41001A99, "{vendor}'s wares, each shown with its Price"),
        ("Buy", 0x4100534A, "drag a ware to your pack, or double-click it"),
        ("Sell", 0x4100534B, "drag one of your things into this window"),
        ("Trade", 0x41005349, "with a player: @give NAME N, @pay NAME N"),
        ("Quote", 0x4100531E, ""),
    ];

    /// <summary>A shopkeeper's word when no content gives one.</summary>
    private const string ShopQuoteFallback = "Coin for goods, goods for coin. That is the oldest law in Dereth.";

    /// <summary>The Pyreal Mote, a plain crafting material, lends the titles a definition the game knows (its look is never drawn).</summary>
    private const uint ShopTitleDefinition = 0x470010FA;

    /// <summary>What an offer costs, whole pyreals.</summary>
    private static uint ShopPrice(StoreOffer offer) => (uint)Math.Ceiling(offer.Price);

    /// <summary>Opens the vendor's stock in the loot window (the old one first closed): its titles, then the wares.</summary>
    private void OpenShopWindow(Connection client, WorldActor vendor)
    {
        if (_world is null || client.Playing is null) return;
        CloseShopWindow(client, tell: false);
        var offers = vendor.StoreOffers.Select((offer, index) => (Offer: offer, Index: index))
            .Where(o => _world.Population.ItemTemplates.ContainsKey(o.Offer.Definition) && o.Offer.Remaining > 0)
            .OrderBy(o => ShopRank(_world.Population.ItemTemplates[o.Offer.Definition])).ThenBy(o => o.Index)
            .Take(ShopWindowSize - ShopTitles.Length).ToList(); // the window holds 32 in all (Script2002.LootList): 5 titles, 27 wares
        if (offers.Count == 0) return;
        client.ShopWindowVendor = vendor.Id;
        client.ShopQuote = ShopQuote(vendor, client.Playing);
        if (_world.Population.ItemTemplates.TryGetValue(ShopTitleDefinition, out var titleBase) ||
            _world.Population.ItemTemplates.TryGetValue(vendor.StoreOffers[offers[0].Index].Definition, out titleBase))
            for (var t = 0; t < ShopTitles.Length; t++)
            {
                var (word, icon, directions) = ShopTitles[t];
                var name = word == "Quote" ? $"{vendor.Name}: \"{client.ShopQuote}\"" : $"{word} - {directions.Replace("{vendor}", vendor.Name)}";
                var title = new SavedItem { Id = _nextShopItem++, Entity = titleBase.Entity, Visual = titleBase.Visual,
                    Name = name, Icon = icon, Authored = true, Quantity = 1 };
                client.ShopItems[title.Id] = (-1 - t, title);
                client.Send(Script2002.CorpseItem(vendor, title));
            }
        foreach (var (_, index) in offers) ShowShopItem(client, vendor, index);
        client.Send(Script2002.OpenedLoot(vendor.Id, client.ShopItems.Keys));
    }

    /// <summary>One offer shown in the window, as an item of the vendor's named with its price (your "Price: ###").</summary>
    private void ShowShopItem(Connection client, WorldActor vendor, int offerIndex)
    {
        var offer = vendor.StoreOffers[offerIndex];
        if (!_world!.Population.ItemTemplates.TryGetValue(offer.Definition, out var template)) return;
        var shown = new SavedItem { Id = _nextShopItem++, Entity = template.Entity, Visual = template.Visual, Implement = template.Implement,
            Mask = template.Mask, Hand = template.Hand, Name = template.Name };
        shown.TakeDefinitionFrom(template);
        shown.Authored = true; shown.NativeName = null; // its literal name, with the price
        shown.Name = $"{offer.Name} - Price: {ShopPrice(offer)}";
        client.ShopItems[shown.Id] = (offerIndex, shown);
        client.Send(Script2002.CorpseItem(vendor, shown));
    }

    /// <summary>The vendor's word for this visit: one of content/npc-life.json's "shopQuotes", with the buyer's name.</summary>
    private string ShopQuote(WorldActor vendor, SavedCharacter buyer)
    {
        var quotes = _npcLife.ShopQuotes;
        var line = quotes.Length == 0 ? ShopQuoteFallback : quotes[Random.Shared.Next(quotes.Length)];
        return line.Replace("{player}", buyer.Name).Replace("{vendor}", vendor.Name);
    }

    /// <summary>
    /// A sale's sound and motion (your "add sound FX to buying and selling", 0.4.74), for everyone near: the vendor speaks (the game's
    /// own talk sounds, effect talk1 0x8100007A when one buys and talk2 0x8100007B when one sells, six voices drawn at random, in
    /// every human, Lugian and Tumerok body's effect table) and bows to a buyer or nods to a seller (the game's bow and nod emotes)
    /// when its body has them. The 2002 data has no coin or till sound that a server can play: its vendor and pyreal sounds came
    /// later. @shopsound tries another effect (a development world's command).
    /// </summary>
    private void ShopReaction(WorldActor vendor, bool bought)
    {
        Broadcast(vendor, DoFx(vendor.Id, vendor.Instance, ++vendor.VisualStamp, ShopSounds[bought ? 0 : 1]));
        var gesture = bought ? 0x41000116u : 0x41000114u; // bow, nod
        if (_world?.Population.Animations.Supports(vendor.Visual, PeaceMode, gesture) == true)
            Broadcast(vendor, Behavior(vendor.Id, vendor.Instance, ++vendor.VisualStamp, gesture));
    }

    /// <summary>The vendor whose shop is open to this client (its window, else its @shop list), if it is still in view; else null.</summary>
    private WorldActor? OpenVendor(Connection client)
    {
        foreach (var id in new[] { client.ShopWindowVendor, client.ShopActor })
            if (id != 0 && client.Visible.Contains(id) && _world?.Population.Actors.TryGetValue(id, out var vendor) == true) return vendor;
        return null;
    }

    /// <summary>The effects a sale plays on the vendor: [buying, selling] (@shopsound changes them on a development world).</summary>
    internal static readonly uint[] ShopSounds = [0x8100007A, 0x8100007B];

    /// <summary>The wares in the window, in its order (the titles left out): @shoptake N counts these.</summary>
    internal static List<ulong> ShopWares(Connection client) => client.ShopItems.Where(p => p.Value.Offer >= 0).Select(p => p.Key).ToList();

    /// <summary>What a title in the window does (examined, double-clicked, or taken): its lines.</summary>
    private List<string> ShopTitleLines(Connection client, int offer)
    {
        var who = client.Playing!;
        var vendor = _world?.Population.Actors.GetValueOrDefault(client.ShopWindowVendor);
        var vendorName = vendor?.Name ?? "The vendor";
        var wares = ShopWares(client).Count;
        switch (ShopTitles[-1 - offer].Title)
        {
            case "Shop":
                return [$"{vendorName}'s shop: {wares} wares in this window, each with its price.",
                        "Buy: take a ware from the window (drag it to your pack or double-click it).",
                        "Sell: drag one of your things into the window, or onto your money bag.",
                        "Trade: @give NAME N, @take and @pay NAME N with another player.",
                        $"Your gold: {who.Gold}."];
            case "Buy":
                return ["Take a ware from this window, by dragging it to your pack or double-clicking it, to buy it for its price.",
                        "Each ware's price shows when the pointer rests on it (\"Price: N\"); @shop lists them all.",
                        $"Your gold: {who.Gold}. Your backpack: {who.Items.Count(i => i.Equipped == 0)} of {Backpack.Capacity}."];
            case "Sell":
            {
                var lines = new List<string> { "Drag one of your things into this window (or onto your money bag) to sell it. What it pays:" };
                var sellable = who.Items.Where(i => i.Equipped == 0 && !i.Bonded && i.Quest == 0).ToList();
                if (vendor is not null)
                    lines.AddRange(sellable.Take(12).Select(i => $"{i.Name}{(i.Quantity > 1 ? $" x{i.Quantity}" : "")}: Price: {SalePrice(vendor, i)}"));
                if (sellable.Count > 12) lines.Add($"... and {sellable.Count - 12} more.");
                if (sellable.Count == 0) lines.Add("Nothing in your backpack can be sold (attuned and quest things cannot).");
                return lines;
            }
            case "Quote":
                return [$"{vendorName} says, \"{client.ShopQuote}\"",
                        "To buy: drag a ware from this window to your pack, or double-click it; you pay the Price its name shows.",
                        "To sell: drag one of your things into this window (or onto your money bag); examine Sell to see what each fetches."];
            default:
                return ["Trade with another player near you: @items lists your pack, @give NAME N offers item N to them,",
                        "they take it with @take, and @pay NAME N gives them N gold."];
        }
    }

    /// <summary>Closes the window: its items go (while the vendor is still in view), then the window.</summary>
    private void CloseShopWindow(Connection client, bool tell = true)
    {
        if (client.ShopWindowVendor == 0) return;
        var vendor = client.ShopWindowVendor;
        if (client.Visible.Contains(vendor))
        {
            foreach (var id in client.ShopItems.Keys) client.Send(DestroyObject(id));
            if (client.OpenLoot == vendor) client.Send(Script2002.ClosedLoot(vendor));
        }
        client.ShopItems.Clear();
        client.ShopWindowVendor = 0;
        if (tell) client.Send(Script2002.Chat("The vendor's window is closed.", 8));
    }

    /// <summary>A loot request about the open shop window: taking an item buys it; closing closes it. False when it is not one.</summary>
    private bool HandleShopWindowRequest(Connection client, LootRequest request)
    {
        if (client.ShopWindowVendor == 0 || request.Container != client.ShopWindowVendor) return false;
        if (request.Function == 0x820E0047) { CloseShopWindow(client, tell: false); return true; }
        if (request.Function != 0x820E0036 || request.Item is not { } itemId) { RejectLoot(client, request, "Take one item at a time from the vendor's window."); return true; }
        if (client.Playing is not { Health: > 0 } character || _world is null || !_world.Population.Actors.TryGetValue(client.ShopWindowVendor, out var vendor) ||
            WorldPopulation.Distance(Position(character), vendor.At) > ShopWindowReach)
        { RejectLoot(client, request, "Stand by the vendor to buy."); CloseShopWindow(client, tell: false); return true; }
        if (!client.ShopItems.TryGetValue(itemId, out var entry) || entry.Offer >= vendor.StoreOffers.Count)
        { RejectLoot(client, request, "That offer is no longer in the window: double-click the vendor again."); return true; }
        if (entry.Offer < 0) { RejectLoot(client, request, string.Join(" ", ShopTitleLines(client, entry.Offer))); return true; } // a title
        if (InCombat(client, character)) { RejectLoot(client, request, "Leave combat before buying items."); return true; }
        if (character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) { RejectLoot(client, request, "Your backpack is full."); return true; }
        var offer = vendor.StoreOffers[entry.Offer];
        if (offer.Remaining == 0) { RejectLoot(client, request, "That offer is sold out until the next restock."); return true; }
        if (!_world.Population.ItemTemplates.TryGetValue(offer.Definition, out var template) || !double.IsFinite(offer.Price) || offer.Price < 1)
        { RejectLoot(client, request, "That stock item is not supported by the server."); return true; }
        var price = ShopPrice(offer);
        if (character.Gold < price) { RejectLoot(client, request, $"You need {price} gold to buy {offer.Name}."); return true; }

        // Made as @buy makes it (MerchantGameplay): the definition's look, icon and slots, an offer's own words and attunement.
        var owned = new SavedItem { Id = NextCharacterItemId(character), Entity = template.Entity, Visual = template.Visual,
            Implement = template.Implement, Mask = template.Mask, Hand = template.Hand, Name = template.Name };
        owned.TakeDefinitionFrom(template);
        owned.Authored = template.Authored; owned.Text = template.Text; owned.Bonded = template.Bonded;
        if (owned.Authored && _ownIcons.TryGetValue(owned.Name, out var icon)) owned.Icon = icon;
        character.Gold -= price;
        if (offer.Remaining != uint.MaxValue) vendor.StoreOffers[entry.Offer] = offer with { Remaining = offer.Remaining - 1 };
        var packSlot = request.MoveData is null ? character.Items.Count(i => i.Equipped == 0)
            : (int)Math.Min(request.TargetSlot, (uint)character.Items.Count(i => i.Equipped == 0));
        character.Items.Add(owned);
        if (request.MoveData is not null) PutInBag(character, owned, packSlot);
        _characters.Save();
        // As corpse loot does it (LootGameplay): the new item first, then the game's move (the shown one out of the window, the new one
        // into the pack), the use finished, the shown one gone; then a fresh one in its place and the window again.
        client.Send(Script2002.Item(character, owned));
        if (request.MoveData is not null) client.Send(Script2002.LootMoved(request, owned, (uint)packSlot));
        if (request.UseTarget is { } target) client.Send(Script2002.ItemUsed(character.Id, itemId, target));
        client.Send(DestroyObject(itemId));
        client.ShopItems.Remove(itemId);
        if (vendor.StoreOffers[entry.Offer].Remaining > 0) ShowShopItem(client, vendor, entry.Offer);
        client.Send(Script2002.OpenedLoot(vendor.Id, client.ShopItems.Keys));
        if (request.MoveData is null) RefreshPack(client, character);
        Script2002.SendVitals(client, character);
        client.Send(Script2002.Chat($"Bought {owned.Name} for {price} gold.{(owned.Bonded ? " It is attuned to you." : "")}", 8));
        ShopReaction(vendor, bought: true);
        Log.Info($"{character.Name} bought {owned.Name} for {price} gold from {vendor.Name}'s window.");
        return true;
    }

    /// <summary>A double-click on an item in the shop window: bought, as a drag to the pack would.</summary>
    private bool UseShopItem(Connection client, ulong itemId, ulong useTarget)
    {
        if (itemId >> 48 != 0x8193 || client.ShopWindowVendor == 0 || !client.ShopItems.TryGetValue(itemId, out var entry) || client.Playing is not { } character) return false;
        if (entry.Offer < 0) // a title: what it does, in the chat
        {
            var word = ShopTitles[-1 - entry.Offer].Title;
            client.Send(Script2002.Chat((word == "Quote" ? "" : word + ": ") + string.Join(" ", ShopTitleLines(client, entry.Offer)), 8));
            client.Send(Script2002.ItemUsed(character.Id, itemId, useTarget)); // the game's use finished, as a buy's is
            return true;
        }
        var source = (uint)client.ShopItems.Keys.ToList().IndexOf(itemId);
        var target = (uint)character.Items.Count(item => item.Equipped == 0);
        HandleShopWindowRequest(client, new LootRequest(0x820E0036, client.ShopWindowVendor, character.Id, itemId) {
            SourceSlot = source, TargetSlot = target, UseTarget = useTarget,
            MoveData = Script2002.CorpsePickup(character.Id, client.ShopWindowVendor, itemId, source, target)
        });
        return true;
    }

    /// <summary>An item dragged from the pack into the open shop window: sold. False when the drag was not into the window.</summary>
    private bool SellIntoShopWindow(Connection client, PackRequest request)
    {
        if (client.ShopWindowVendor == 0 || request.Target != client.ShopWindowVendor) return false;
        var who = client.Playing!;
        void Refuse(string why) { client.Send(request.Reply(error: 1032)); client.Send(Script2002.Chat(why)); }
        if (_world is null || !_world.Population.Actors.TryGetValue(client.ShopWindowVendor, out var vendor) ||
            WorldPopulation.Distance(Position(who), vendor.At) > ShopWindowReach) { Refuse("Stand by the vendor to sell."); return true; }
        var bag = who.Items.Where(i => i.Equipped == 0).ToList();
        if (request.Slot >= bag.Count || bag[(int)request.Slot].Id != request.Item) { Refuse("Your backpack has changed; try again."); return true; }
        var item = bag[(int)request.Slot];
        if (item.Bonded || item.Quest != 0) { Refuse($"{item.Name} is attuned to you and cannot be sold."); return true; }
        if (item.Quantity != request.Quantity) { Refuse("Sell the whole stack at once."); return true; }
        var price = SalePrice(vendor, item);
        if (who.Gold > uint.MaxValue - price) { Refuse("Your gold pouch is full."); return true; }
        who.Items.Remove(item);
        who.Gold += price;
        _characters.Save();
        // Out of the pack as a drop goes (GroundItemGameplay), then gone.
        client.Send(request.Reply(item, uint.MaxValue, contain: false));
        client.Send(DestroyObject(item.Id, item.InstanceFor(who)));
        Script2002.SendVitals(client, who);
        client.Send(Script2002.Chat($"Sold {item.Name} for {price} gold.", 8));
        ShopReaction(vendor, bought: false);
        Log.Info($"{who.Name} sold {item.Name} for {price} gold to {vendor.Name}.");
        return true;
    }

    /// <summary>What a vendor pays for the item, each piece of a stack alike (SaleRules.cs).</summary>
    private uint SalePrice(WorldActor vendor, SavedItem item)
    {
        var asking = vendor.StoreOffers.Where(o => _world!.Population.ItemTemplates.TryGetValue(o.Definition, out var t) && t.Entity == item.Entity &&
                                                   (o.Name == item.Name || !item.Authored)).Select(o => o.Price).DefaultIfEmpty(0).Max();
        var each = SaleRules.Price(asking, LowestAsk(item.Entity), (item.Mask & Apparel.AllSlots) != 0, item.LootGrade, TreasureCatalog.MaximumGrade);
        return checked(each * Math.Max(1u, item.Quantity));
    }

    /// <summary>Twice a second: a window whose buyer has walked away from its vendor closes.</summary>
    private void TickShopWindows()
    {
        foreach (var client in _clients.Values.Where(c => c.ShopWindowVendor != 0).ToList())
            if (client.Playing is not { Health: > 0 } character || _world is null || !_world.Population.Actors.TryGetValue(client.ShopWindowVendor, out var vendor) ||
                !client.Visible.Contains(vendor.Id) || WorldPopulation.Distance(Position(character), vendor.At) > ShopWindowReach)
                CloseShopWindow(client);
    }
}
