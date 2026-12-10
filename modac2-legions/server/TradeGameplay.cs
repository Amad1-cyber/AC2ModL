// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>One trade between two players in the game's own trade window: who offers what, and who has accepted.</summary>
internal sealed class TradeSession
{
    public required Connection Master { get; init; }
    public required Connection Slave { get; init; }
    public Dictionary<ulong, uint> MasterItems { get; } = new();
    public Dictionary<ulong, uint> SlaveItems { get; } = new();
    public bool MasterAccepted { get; set; }
    public bool SlaveAccepted { get; set; }
    /// <summary>Whether the one asked has said yes (the window is open for trading); and when they were asked.</summary>
    public bool Opened { get; set; }
    public float AskedAt { get; set; }
    public Connection Other(Connection side) => side == Master ? Slave : Master;
    public Dictionary<ulong, uint> ItemsOf(Connection side) => side == Master ? MasterItems : SlaveItems;
    public void Accept(Connection side, bool accepted) { if (side == Master) MasterAccepted = accepted; else SlaveAccepted = accepted; }
    public bool AcceptedBy(Connection side) => side == Master ? MasterAccepted : SlaveAccepted;
}

/// <summary>
/// The 2002 game's own trade window between two players (0.4.75; your "add and update also to the game: … the game's own trade window
/// between players" and "create a GUI for crafting/selling/buying/trading"). The 2002 game has the whole of it: its trade messages
/// carry the retail numbers (AC2RE's WM_Trade), and its handlers take the retail arguments:
/// <list type="bullet">
/// <item>it is asked for when a player drags something from the pack onto another player (CInventorySystem 0x15 sends
/// OpenTradeNegotiations 0x8215002F with that player), or says <c>@tradewith NAME</c>; the server registers the two (BeRegistered
/// 0x82150046: the partner's name, the one asked, the one asking), and the one asked sees the game's own question ("… wishes to trade
/// with you. Do you accept?"); its Yes sends OpenTradeNegotiations back with the one asking (seen in the real game, 1 December), and
/// then the window opens on both screens (BeOpened 0x8215004E); No, or no answer within <see cref="TradeAskSeconds"/>, ends it;</item>
/// <item>a thing dragged into the window is offered (OfferTradeItem 0x82150015: amount, item): both windows show it (BeOffered
/// 0x82150044: amount, item, from whom), the partner's game first told of the item as one the offerer holds; taken back, it goes
/// (RevokeTradeItem 0x8215003F, BeRevoked 0x82150048); any change takes back both acceptances;</item>
/// <item>Accept (the window's Confirm Trade: AcceptTrade 0x82150035, BeAccepted 0x82150050) from both makes the exchange: each thing
/// leaves one pack and a copy with a new identity enters the other's, as @give and @take do; then the window is cleared for another
/// exchange (BeReset 0x82150052) and stays open until either closes it (a close is told as "your partner has ended this trade
/// session", which the first try said after every exchange: the real-game check of 1 December).
/// Decline takes one's acceptance back (DeclineTrade 0x82150023, BeDeclined 0x8215004F); Reset clears both sides (ResetTrade
/// 0x8215002E, BeReset 0x82150052); Close ends it (CloseTradeNegotiations 0x8215003E).</item>
/// </list>
/// It also ends if the two are more than <see cref="TradeDistance"/> apart, either dies, travels or leaves the world. Attuned and quest
/// things cannot be offered; gold goes with <c>@pay NAME N</c>. The offered amount is what changes hands: a part of a stack of
/// materials leaves the rest with its owner, anything else goes whole, and a stack that shrank below its offer is not traded
/// (0.5.2 build 157).
/// </summary>
internal sealed partial class GameServer
{
    private const float TradeDistance = 10, TradeAskSeconds = 60;
    private const uint TradeTooFar = 6013, TradeAlreadyTrading = 6006, TradeGeneralFailure = 6023, TradeTooManyItems = 6014,
        TradeInCombat = 6024, TradeDeath = 6017, TradeLogout = 6016, TradeTeleport = 6020;

    private static RawMessage TradeRegistered(string partner, ulong slave, ulong master) => Script2002.Call(0x82150046, Script2002.Build(w =>
    { Script2002.Text(w, partner); Script2002.Identity(w, slave); Script2002.Identity(w, master); }));
    private static RawMessage TradeOpened() => Script2002.Call(0x8215004E, []);
    private static RawMessage TradeOffered(uint amount, ulong item, ulong from) => Script2002.Call(0x82150044, Script2002.Build(w =>
    { Script2002.Integer(w, amount); Script2002.Identity(w, item); Script2002.Identity(w, from); }));
    private static RawMessage TradeRevoked(ulong item, ulong from) => Script2002.Call(0x82150048, Script2002.Build(w =>
    { Script2002.Identity(w, item); Script2002.Identity(w, from); }));
    private static RawMessage TradeAccepted(ulong from) => Script2002.Call(0x82150050, Script2002.Build(w => Script2002.Identity(w, from)));
    private static RawMessage TradeDeclined(ulong from) => Script2002.Call(0x8215004F, Script2002.Build(w => Script2002.Identity(w, from)));
    private static RawMessage TradeReset() => Script2002.Call(0x82150052, []);
    private static RawMessage TradeClosed(uint error, ulong from) => Script2002.Call(0x82150053, Script2002.Build(w =>
    { Script2002.Integer(w, error); Script2002.Identity(w, from); }));
    private static RawMessage TradeFailed(uint error) => Script2002.Call(0x82150051, Script2002.Build(w => Script2002.Integer(w, error)));

    /// <summary>A trade asked for (the game's drag onto a player, or @tradewith NAME): registered and opened on both screens.</summary>
    private void OpenTrade(Connection client, ulong target)
    {
        if (client.Playing is not { Health: > 0 } who) { client.Send(TradeFailed(TradeDeath)); return; }
        void Refuse(uint error, string why) { client.Send(TradeFailed(error)); client.Send(Script2002.Chat(why)); }
        // The one asked says yes: the game's own question sends the request back, naming the one who asked.
        if (client.Trade is { Opened: false } asked && asked.Slave == client && asked.Master.Playing?.Id == target)
        {
            asked.Opened = true;
            asked.Master.Send(TradeOpened()); asked.Slave.Send(TradeOpened());
            asked.Master.Send(Script2002.Chat($"{who.Name} accepts: drag things into the trade window, then Confirm.", 8));
            client.Send(Script2002.Chat($"You are trading with {asked.Master.Playing!.Name}: drag things into the window, then Confirm. Gold goes with @pay {asked.Master.Playing.Name} N.", 8));
            Log.Info($"Trade: {who.Name} accepted the trade {asked.Master.Playing.Name} asked for.");
            return;
        }
        if (client.Trade is not null) { Refuse(TradeAlreadyTrading, "You are already trading: close that trade first."); return; }
        var partner = _clients.Values.FirstOrDefault(c => c != client && c.Playing?.Id == target && c.SceneReady);
        if (partner?.Playing is not { } other || !client.Visible.Contains(target))
        { Refuse(TradeGeneralFailure, "You can trade only with another player you can see."); return; }
        if (other.Health == 0) { Refuse(TradeDeath, $"{other.Name} cannot trade now."); return; }
        if (partner.Trade is not null) { Refuse(TradeAlreadyTrading, $"{other.Name} is already trading with someone."); return; }
        if (WorldPopulation.Distance(Position(who), Position(other)) > TradeDistance)
        { Refuse(TradeTooFar, $"Stand within {TradeDistance:0} m of {other.Name} to trade."); return; }
        if (InCombat(client, who) || InCombat(partner, other)) { Refuse(TradeInCombat, "Nobody can trade in the middle of a fight."); return; }
        var trade = new TradeSession { Master = client, Slave = partner, AskedAt = Elapsed };
        client.Trade = trade; partner.Trade = trade;
        client.Send(TradeRegistered(other.Name, other.Id, who.Id));
        partner.Send(TradeRegistered(who.Name, other.Id, who.Id));
        client.Send(Script2002.Chat($"You asked {other.Name} to trade; the window opens when they say yes.", 8));
        partner.Send(Script2002.Chat($"{who.Name} wants to trade: answer Yes in the trade window (or say @tradeyes), or No.", 8));
        Log.Info($"Trade: {who.Name} asked {other.Name} to trade.");
    }

    /// <summary>A thing dragged into the trade window: shown on both sides; both acceptances taken back.</summary>
    private void OfferTradeItem(Connection client, uint amount, ulong itemId)
    {
        if (client.Trade is not { Opened: true } trade || client.Playing is not { } who) { client.Send(TradeFailed(6002)); return; }
        var partner = trade.Other(client);
        var item = who.Items.FirstOrDefault(i => i.Id == itemId && i.Equipped == 0);
        void Refuse(string why) { client.Send(TradeRevoked(itemId, who.Id)); client.Send(Script2002.Chat(why)); }
        if (item is null) { Refuse("Only things in your backpack can be traded (take off what you wear or hold first)."); return; }
        if (item.Bonded || item.Quest != 0) { Refuse($"{item.Name} is attuned to you and cannot be traded."); return; }
        var mine = trade.ItemsOf(client);
        if (mine.Count >= 24 && !mine.ContainsKey(item.Id)) { client.Send(TradeFailed(TradeTooManyItems)); Refuse("A trade holds at most 24 things a side."); return; }
        // The amount the window asks for: all of a stack, or, for a stack of materials (as the pack's split allows), a part of it, and
        // then only that part changes hands (0.5.2 build 157; before, the whole stack went whatever amount was shown).
        var offered = amount == 0 || amount >= item.Quantity ? item.Quantity : amount;
        if (offered < item.Quantity && !Splittable(item))
        { Refuse($"Only a stack of materials can be offered in part: offer all {item.Quantity} {item.Name}."); return; }
        if (partner.Playing is { } other && other.Items.Count(i => i.Equipped == 0) + mine.Keys.Count(id => id != item.Id) + 1 > Backpack.Capacity)
        { Refuse($"{other.Name}'s backpack has no room for more."); return; }
        mine[item.Id] = offered;
        // The partner's game learns of the thing as one the offerer holds (like a corpse's loot, held by its container).
        partner.Send(Script2002.HeldBy(who.Id, item));
        TakeBackAcceptances(trade);
        client.Send(TradeOffered(mine[item.Id], item.Id, who.Id));
        partner.Send(TradeOffered(mine[item.Id], item.Id, who.Id));
    }

    /// <summary>A thing taken back out of the trade window.</summary>
    private void RevokeTradeItem(Connection client, ulong itemId)
    {
        if (client.Trade is not { } trade || client.Playing is not { } who || !trade.ItemsOf(client).Remove(itemId)) return;
        var partner = trade.Other(client);
        TakeBackAcceptances(trade);
        client.Send(TradeRevoked(itemId, who.Id));
        partner.Send(TradeRevoked(itemId, who.Id));
        partner.Send(DestroyObject(itemId));
    }

    /// <summary>Any change to what is offered: both must accept again.</summary>
    private static void TakeBackAcceptances(TradeSession trade)
    {
        foreach (var side in new[] { trade.Master, trade.Slave })
            if (trade.AcceptedBy(side) && side.Playing is { } who)
            {
                trade.Accept(side, false);
                trade.Master.Send(TradeDeclined(who.Id)); trade.Slave.Send(TradeDeclined(who.Id));
            }
    }

    /// <summary>Accept: shown to both; when both have accepted, the exchange.</summary>
    private void AcceptTrade(Connection client)
    {
        if (client.Trade is not { Opened: true } trade || client.Playing is not { } who) { client.Send(TradeFailed(6002)); return; }
        if (trade.MasterItems.Count + trade.SlaveItems.Count == 0)
        { client.Send(TradeFailed(6003)); client.Send(Script2002.Chat("Nothing is offered yet: drag something into the window first.")); return; }
        trade.Accept(client, true);
        trade.Master.Send(TradeAccepted(who.Id)); trade.Slave.Send(TradeAccepted(who.Id));
        if (trade.MasterAccepted && trade.SlaveAccepted) CompleteTrade(trade);
        else trade.Other(client).Send(Script2002.Chat($"{who.Name} accepts the trade. Accept too to make it.", 8));
    }

    /// <summary>Decline: one's acceptance taken back.</summary>
    private void DeclineTrade(Connection client)
    {
        if (client.Trade is not { } trade || client.Playing is not { } who) return;
        if (!trade.Opened) { CloseTrade(client, 0, client == trade.Slave ? $"{who.Name} does not want to trade." : $"{who.Name} took back the request to trade."); return; }
        trade.Accept(client, false);
        trade.Master.Send(TradeDeclined(who.Id)); trade.Slave.Send(TradeDeclined(who.Id));
    }

    /// <summary>Reset: both sides cleared.</summary>
    private void ResetTrade(Connection client)
    {
        if (client.Trade is not { } trade) return;
        foreach (var side in new[] { trade.Master, trade.Slave })
        {
            var partner = trade.Other(side);
            foreach (var id in trade.ItemsOf(side).Keys) partner.Send(DestroyObject(id));
            trade.ItemsOf(side).Clear();
        }
        trade.MasterAccepted = trade.SlaveAccepted = false;
        trade.Master.Send(TradeReset()); trade.Slave.Send(TradeReset());
    }

    /// <summary>Ends the trade on both screens (the partner's copies of offered things go).</summary>
    private void CloseTrade(Connection client, uint error = 0, string? why = null)
    {
        if (client.Trade is not { } trade) return;
        trade.Master.Trade = null; trade.Slave.Trade = null;
        var from = client.Playing?.Id ?? 0;
        foreach (var side in new[] { trade.Master, trade.Slave })
        {
            var partner = trade.Other(side);
            foreach (var id in trade.ItemsOf(side).Keys) partner.Send(DestroyObject(id));
            side.Send(TradeClosed(error, from));
            if (why is not null) side.Send(Script2002.Chat(why, 8));
        }
    }

    /// <summary>Both accepted: each offered thing leaves one pack and a copy with a new identity enters the other's (as @take does).</summary>
    private void CompleteTrade(TradeSession trade)
    {
        if (trade.Master.Playing is not { } a || trade.Slave.Playing is not { } b) { CloseTrade(trade.Master, TradeGeneralFailure); return; }
        var fromA = Offered(trade.MasterItems, a); var fromB = Offered(trade.SlaveItems, b);
        if (fromA is null || fromB is null)
        { CloseTrade(trade.Master, TradeGeneralFailure, "The trade could not be made: something offered is no longer in its owner's pack, or fewer of it are."); return; }
        // A whole thing leaves its owner's pack, a part of a stack leaves the stack where it is; each thing received takes a place.
        if (a.Items.Count(i => i.Equipped == 0) - fromA.Count(o => o.Amount == o.Item.Quantity) + fromB.Count > Backpack.Capacity ||
            b.Items.Count(i => i.Equipped == 0) - fromB.Count(o => o.Amount == o.Item.Quantity) + fromA.Count > Backpack.Capacity)
        { CloseTrade(trade.Master, TradeTooManyItems, "The trade could not be made: a backpack would be too full."); return; }
        // The window is cleared first (the partner's copies of the offered things go), then the things change hands.
        foreach (var side in new[] { trade.Master, trade.Slave })
        {
            foreach (var id in trade.ItemsOf(side).Keys) trade.Other(side).Send(DestroyObject(id));
            trade.ItemsOf(side).Clear();
        }
        trade.MasterAccepted = trade.SlaveAccepted = false;
        trade.Master.Send(TradeReset()); trade.Slave.Send(TradeReset());
        var gave = Hand(trade.Master, a, trade.Slave, b, fromA);
        var got = Hand(trade.Slave, b, trade.Master, a, fromB);
        _characters.Save();
        string List(List<string> names) => names.Count == 0 ? "nothing" : string.Join(", ", names);
        trade.Master.Send(Script2002.Chat($"Trade made with {b.Name}: you gave {List(gave)} and received {List(got)}. The window stays open for more; close it when you are done.", 8));
        trade.Slave.Send(Script2002.Chat($"Trade made with {a.Name}: you gave {List(got)} and received {List(gave)}. The window stays open for more; close it when you are done.", 8));
        Log.Info($"Trade: {a.Name} gave {List(gave)} to {b.Name} for {List(got)}.");
    }

    /// <summary>Whether a part of this stack can go on its own: an unbound, uncrafted material (the pack's split rule, PackGameplay).</summary>
    private bool Splittable(SavedItem item) => item.Mask == 0 && item.Quest == 0 && item.CraftedRecipe == 0 && !item.Bonded &&
        _world?.Population.Crafting.Materials.Values.Any(m => m.Entity == item.Entity) == true;

    /// <summary>What one side offers, each thing with its amount; null when one has left the pack, is now attuned, or holds fewer
    /// than were offered (a stack split, sold or spent after it was offered).</summary>
    private static List<(SavedItem Item, uint Amount)>? Offered(Dictionary<ulong, uint> offers, SavedCharacter owner)
    {
        var list = new List<(SavedItem Item, uint Amount)>();
        foreach (var (id, amount) in offers)
        {
            if (owner.Items.FirstOrDefault(i => i.Id == id && i.Equipped == 0) is not { } item || amount == 0 || amount > item.Quantity ||
                item.Bonded || item.Quest != 0) return null;
            list.Add((item, amount));
        }
        return list;
    }

    /// <summary>Things moved from one pack to the other: a whole thing gone from the giver's game, or its stack made smaller; new
    /// in the receiver's. Their names.</summary>
    private List<string> Hand(Connection giverClient, SavedCharacter giver, Connection receiverClient, SavedCharacter receiver, List<(SavedItem Item, uint Amount)> items)
    {
        var names = new List<string>();
        foreach (var (item, amount) in items)
        {
            if (amount >= item.Quantity)
            {
                giver.Items.Remove(item);
                giverClient.Send(DestroyObject(item.Id, item.InstanceFor(giver)));
            }
            else { item.Quantity -= amount; RefreshCraftItem(giverClient, item, true); }
            var received = new SavedItem
            {
                Id = NextCharacterItemId(receiver), Entity = item.Entity, Visual = item.Visual, Implement = item.Implement, Mask = item.Mask,
                Hand = item.Hand, Name = item.Name, Quest = item.Quest, Quantity = amount, CraftedRecipe = item.CraftedRecipe,
                CraftedBy = item.CraftedBy, CraftQuality = item.CraftQuality, LootGrade = item.LootGrade, Authored = item.Authored, Text = item.Text,
                ArmourOverride = item.ArmourOverride, ExperienceBonus = item.ExperienceBonus, PartLevel = item.PartLevel, BountyXp = item.BountyXp,
                DamageLow = item.DamageLow, DamageHigh = item.DamageHigh
            };
            received.TakeDefinitionFrom(item);
            received.CopyCraftStateFrom(item);
            received.NativeName = item.NativeName; received.Icon = item.Icon;
            receiver.Items.Add(received);
            receiverClient.Send(Script2002.Item(receiver, received));
            names.Add(amount > 1 ? $"{item.Name} x{amount}" : item.Name);
        }
        if (items.Count > 0) { RefreshPack(giverClient, giver); RefreshPack(receiverClient, receiver); }
        return names;
    }

    /// <summary>Twice a second: a trade whose two have parted, died or left ends.</summary>
    private void TickTrades()
    {
        foreach (var client in _clients.Values.Where(c => c.Trade is { } t && t.Master == c).ToList())
        {
            var trade = client.Trade!;
            if (trade.Master.Playing is not { } a || trade.Slave.Playing is not { } b || !trade.Master.SceneReady || !trade.Slave.SceneReady)
                CloseTrade(client, TradeLogout, "The trade ended: one of you left.");
            else if (a.Health == 0 || b.Health == 0) CloseTrade(client, TradeDeath, "The trade ended: one of you died.");
            else if (WorldPopulation.Distance(Position(a), Position(b)) > TradeDistance * 1.5f)
                CloseTrade(client, TradeTooFar, "The trade ended: you walked too far apart.");
            else if (!trade.Opened && Elapsed - trade.AskedAt > TradeAskSeconds)
                CloseTrade(client, 6015, $"{b.Name} did not answer the request to trade.");
        }
    }

    /// <summary>@tradewith NAME: the trade window with a player near you (as dragging something onto them opens it).</summary>
    private bool HandleTradeCommand(Connection client, string text)
    {
        var command = text.Trim();
        // @tradeyes / @tradeno: the answer to a request to trade, as the game's own Yes and No give it.
        if (command.Equals("@tradeyes", StringComparison.OrdinalIgnoreCase))
        {
            if (client.Trade is { Opened: false } asked && asked.Slave == client && asked.Master.Playing is { } asker) OpenTrade(client, asker.Id);
            else client.Send(Script2002.Chat("Nobody is asking you to trade."));
            return true;
        }
        if (command.Equals("@tradeno", StringComparison.OrdinalIgnoreCase))
        {
            if (client.Trade is { Opened: false }) DeclineTrade(client); else client.Send(Script2002.Chat("Nobody is asking you to trade."));
            return true;
        }
        if (!command.StartsWith("@tradewith", StringComparison.OrdinalIgnoreCase)) return false;
        var name = command[10..].Trim();
        if (name.Length == 0) { client.Send(Script2002.Chat("Use @tradewith NAME, or drag something from your pack onto the player.")); return true; }
        var partner = _clients.Values.FirstOrDefault(c => c != client && c.Playing?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true && c.SceneReady);
        if (partner?.Playing is not { } other) { client.Send(Script2002.Chat($"Nobody called {name} is here.")); return true; }
        OpenTrade(client, other.Id);
        return true;
    }
}
