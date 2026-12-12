// SPDX-License-Identifier: AGPL-3.0-only
// Single-item pickup follows the real 6330 request recorded on 2026-11-28 and its own inventory scripts.
// The other container actions retain the reference layouts until captured from the 2002 game.
using AC2RE.Definitions;

namespace MODAC2.Server;

internal readonly record struct LootRequest(uint Function, ulong Container, ulong Player, ulong? Item)
{
    public uint SourceSlot { get; init; }
    public uint TargetSlot { get; init; }
    public byte[]? MoveData { get; init; }
    public ulong? UseTarget { get; init; }

    private const uint Open = 0x820E000C, Close = 0x820E0047, Take = 0x820E0036,
        TakeAll = 0x820E0068, Transmute = 0x820E006C;

    public static bool LooksLikeLoot(uint function, byte[] bytes) =>
        function is Open or Close or TakeAll or Transmute ||
        function == Take && bytes.Length >= 88 && Word(bytes, 24) == 42 && (Word(bytes, 84) >> 16) == 0x8140 ||
        // The Legions game's drag out of a corpse: its 51-word InvMoveDesc from a 0x8140… container (fromId, words 16-17).
        function == Take && Script2002.IsLegionsMove(bytes) && (Word(bytes, 28 + 17 * 4) >> 16) == 0x8140;

    public static bool TryRead(uint function, byte[] bytes, out LootRequest request)
    {
        request = default;
        if (function is Open or Close)
        {
            if (bytes.Length != 12 || Word(bytes, 0) != 2) return false;
            var container = Identity(bytes, 4);
            if (container is 0 or ulong.MaxValue) return false;
            request = new LootRequest(function, container, 0, null);
            return true;
        }

        if (function == TakeAll)
        {
            if (bytes.Length != 100 || !Words(bytes, 0, [5, 1, 1, 0x44000100, 0, 0x20EF0000, 14])) return false;
            var f = Enumerable.Range(0, 14).Select(i => Word(bytes, 28 + i * 4)).ToArray();
            var container = Pair(f, 6); var player = Pair(f, 12);
            var expected = new uint[14]; expected[2] = 1; expected[8] = uint.MaxValue; expected[11] = uint.MaxValue;
            foreach (var i in new[] { 6, 7, 12, 13 }) expected[i] = f[i];
            byte[] tags = [2, 2, 2, 2, 2, 2, 0x82, 0xCD, 1, 2, 2, 1, 0x82, 0xCD];
            if (!f.SequenceEqual(expected) || !Tags(bytes, 84, tags) || bytes[98] != 0 || bytes[99] != 0 ||
                container is 0 or ulong.MaxValue || container == player || player is 0 or ulong.MaxValue) return false;
            request = new LootRequest(function, container, player, null);
            return true;
        }

        if (function == Transmute)
        {
            if (bytes.Length != 104 || !Words(bytes, 0, [5, 1, 1, 0x44000100, 0, 0x234B0000, 15])) return false;
            var f = Enumerable.Range(0, 15).Select(i => Word(bytes, 28 + i * 4)).ToArray();
            var container = Pair(f, 8); var player = Pair(f, 13);
            var expected = new uint[15]; expected[2] = uint.MaxValue; expected[3] = 1; expected[10] = uint.MaxValue;
            foreach (var i in new[] { 8, 9, 13, 14 }) expected[i] = f[i];
            byte[] tags = [2, 2, 1, 2, 2, 2, 2, 2, 0x82, 0xCD, 1, 2, 2, 0x82, 0xCD];
            if (!f.SequenceEqual(expected) || !Tags(bytes, 88, tags) || bytes[103] != 0 ||
                container is 0 or ulong.MaxValue || container == player || player is 0 or ulong.MaxValue) return false;
            request = new LootRequest(function, container, player, null);
            return true;
        }

        if (function == Take && Script2002.IsLegionsMove(bytes)) return TryReadLegionsTake(function, bytes, out request);
        // One 42-word InvMoveDesc (not the later client's 51). Graph ids belong to the client and vary per request.
        if (function != Take || bytes.Length != 240 || !Words(bytes, 0, [5, 1]) || Word(bytes, 8) is 0 or uint.MaxValue ||
            !Words(bytes, 12, [0x44000100, 0, 0x01F80000, 42]) || bytes[238] != 0 || bytes[239] != 0) return false;
        var fields = Enumerable.Range(0, 42).Select(i => Word(bytes, 28 + i * 4)).ToArray();
        var identitySlots = new HashSet<int> { 2, 7, 13, 23, 26, 29, 35 };
        for (var i = 0; i < 42; i++)
        {
            var tag = bytes[196 + i];
            if (identitySlots.Contains(i) ? tag is not (0x82 or 0x84) :
                identitySlots.Contains(i - 1) ? tag != 0xCD : tag is not (2 or 4)) return false;
        }
        var owner = Pair(fields, 2); var source = Pair(fields, 13); var item = Pair(fields, 35);
        // Only a whole single item from a creature into the player's pack is supported here. Client metadata never
        // grants an item: ownership, source ordinal, distance, contents and capacity are checked against server state.
        if (Pair(fields, 7) != owner || Pair(fields, 29) != source || Pair(fields, 23) != item ||
            Pair(fields, 26) != owner || fields[1] >= 32 || fields[32] != fields[1] ||
            fields[9] >= Backpack.Capacity || fields[19] != fields[9] || fields[41] != fields[9] ||
            fields[10] != 0x24 || fields[12] != 0x1F || fields[18] != 1 || fields[21] != 1 ||
            fields[33] != 0 || fields[37] != 0 || fields[38] != 1 || fields[39] != 0 ||
            source is 0 or ulong.MaxValue || source == owner || owner is 0 or ulong.MaxValue ||
            item is 0 or ulong.MaxValue || item == owner || item == source) return false;
        request = new LootRequest(function, source, owner, item) {
            SourceSlot = fields[1], TargetSlot = fields[9], MoveData = (byte[])bytes.Clone()
        };
        return true;
    }

    /// <summary>
    /// A Legions drag of one item out of a corpse into the pack (engine 1.0.9.234; until then the Legions game's 51-word move was read
    /// as a pack move and refused): AC2RE's InvMoveDesc, read as PackRequest reads it: targetId 2, targetSlot 11, fromId 16, quantity
    /// 26, fromSlot 39, itemId 44. Only a whole item from another container into the player's own pack; the server checks the rest.
    /// </summary>
    private static bool TryReadLegionsTake(uint function, byte[] bytes, out LootRequest request)
    {
        request = default;
        uint F(int index) => Word(bytes, 28 + index * 4);
        ulong Id(int index) => F(index) | ((ulong)F(index + 1) << 32);
        if (Word(bytes, 0) != 5 || Word(bytes, 4) != 1 || Word(bytes, 12) != 0x44000100 || Word(bytes, 16) != 0) return false;
        var owner = Id(2); var source = Id(16); var item = Id(44);
        if (owner is 0 or ulong.MaxValue || source is 0 or ulong.MaxValue || item is 0 or ulong.MaxValue ||
            source == owner || item == owner || item == source || F(39) >= 32) return false;
        // A target slot of -1 (or past the pack) is the end of it; HandleLootRequest caps it at the pack's count.
        var target = F(11) >= Backpack.Capacity ? (uint)Backpack.Capacity : F(11);
        request = new LootRequest(function, source, owner, item) { SourceSlot = F(39), TargetSlot = target, MoveData = (byte[])bytes.Clone() };
        return true;
    }

    private static uint Word(byte[] data, int offset) => BitConverter.ToUInt32(data, offset);
    private static ulong Identity(byte[] data, int offset) => BitConverter.ToUInt64(data, offset);
    private static ulong Pair(uint[] data, int offset) => data[offset] | ((ulong)data[offset + 1] << 32);
    private static bool Words(byte[] data, int offset, uint[] expected) =>
        data.Length >= offset + expected.Length * 4 && expected.Select((value, index) => Word(data, offset + index * 4) == value).All(value => value);
    private static bool Tags(byte[] data, int offset, byte[] expected) =>
        data.Length >= offset + expected.Length && data.AsSpan(offset, expected.Length).SequenceEqual(expected);
}

internal sealed class PendingCorpseLoot(ulong owner, List<SavedItem> items)
{
    public ulong Owner { get; } = owner;
    public List<SavedItem> Items { get; } = items;
}

internal sealed partial class GameServer
{
    private readonly Dictionary<ulong, PendingCorpseLoot> _corpseLoot = new();
    private ulong _nextCorpseItem;

    /// <summary>The game's Initiate Moccasins: the observed tables of 13 creature kinds (and their kin's) name them, and they came off corpses so
    /// often that the loot read as moccasins (1 December 2026, your "instead of the main loot item being an initiate moccasins, let it be gold").</summary>
    internal const uint InitiateMoccasins = 0x47001009;

    /// <summary>The game's Wood Dagger: one of the commonest drops of the observed tables, so the loot read as wooden daggers (1.0.4, your
    /// "change the main drop of the enemies to drop gold instead of wooden daggers mainly, small amounts of it"): pyreal gold instead, as
    /// the moccasins are.</summary>
    internal const uint WoodDagger = 0x47000F25;

    /// <summary>The drops paid out as pyreal gold instead of given as the item.</summary>
    internal static bool GoldInstead(uint entity) => entity is InitiateMoccasins or WoodDagger;

    /// <summary>The pyreal gold in place of one drawn pair of Initiate Moccasins: three a level of the creature, at least 5.</summary>
    internal static uint MoccasinGold(uint level) => Math.Max(5, level * 3);

    /// <param name="gold">Pyreal gold found in place of Initiate Moccasins the draw chose (already added to the killer's purse).</param>
    private int DropCorpseLoot(WorldActor actor, SavedCharacter owner, out uint gold)
    {
        gold = 0;
        if (_corpseLoot.Count >= 4096 || _world is null) return 0;
        var population = _world.Population;
        if (actor.CraftLoot is { } fixedItems)
        {
            var authored = ChosenTreasure(fixedItems);
            if (authored.Count != 0) _corpseLoot[actor.Id] = new PendingCorpseLoot(owner.Id, authored);
            return authored.Count;
        }
        var chosen = new List<SavedItem>();
        // Its own observed table, else its kin's (Kingsland's rule for the kinds the captures never saw drop anything).
        if ((population.LootBundles.TryGetValue(actor.Entity, out var table) ||
             population.LootKin.TryGetValue(actor.Entity, out var kin) && population.LootBundles.TryGetValue(kin, out table)) &&
            table.Sum(bundle => (long)bundle.Weight) is var total and > 0)
        {
            // One draw from the table; a community event with more loot draws again (LiveWorldGameplay.cs), at most 8 items.
            for (var draw = 0; draw < CommunityLoot() && chosen.Count < 8; draw++)
            {
                var roll = Random.Shared.NextInt64(total);
                ObservedLootBundle selected = table[^1];
                foreach (var bundle in table)
                {
                    if (roll < bundle.Weight) { selected = bundle; break; }
                    roll -= bundle.Weight;
                }
                chosen.AddRange(selected.Items.Take(8 - chosen.Count));
            }
        }
        // Initiate Moccasins and Wood Daggers are never the loot: each one drawn is pyreal gold instead, paid to the killer.
        var moccasins = chosen.RemoveAll(template => GoldInstead(template.Entity));
        if (moccasins > 0) { gold = (uint)moccasins * MoccasinGold(actor.Level); owner.Gold += gold; }
        var items = chosen.Select(template => CorpseItem(template, 0)).ToList();
        // A trophy of its own kind for crafting, by chance (TrophyGameplay.cs, 0.4.73).
        if (items.Count < 8 && RollTrophy(actor) is { } trophy) items.Add(CorpseItem(trophy, 0));
        // A humanoid's head and the parts hard blows cut off it (BodyPartsGameplay.cs, 0.4.73).
        items.AddRange(HeadAndParts(actor).Take(Math.Max(0, 8 - items.Count)));
        // Kingsland's treasure on top: weapons, armour, shields and jewels in five grades (TreasureCatalog).
        items.AddRange(RollTreasure(actor, owner).Take(8 - items.Count));
        // And by chance a piece of Kingsland's armoury (ArmouryGameplay.cs, 0.4.77) made for the killer's body.
        if (items.Count < 8 && RollArmouryDrop(actor, owner) is { } armoury) items.Add(armoury);
        if (items.Count == 0) return 0;
        _corpseLoot[actor.Id] = new PendingCorpseLoot(owner.Id, items);
        return items.Count;
    }

    private List<SavedItem> ChosenTreasure(IEnumerable<uint> definitions) =>
        definitions.Select(definition => CorpseItem(_world!.Population.ItemTemplates[definition], 0)).ToList();

    /// <summary>A corpse's copy of an item definition, in a treasure grade (0: as found).</summary>
    private SavedItem CorpseItem(SavedItem template, int grade)
    {
        var item = new SavedItem {
            Id = 0x8191000000000000UL | (++_nextCorpseItem & 0x0000FFFFFFFFFFFFUL),
            Entity = template.Entity, Visual = template.Visual, Implement = template.Implement,
            Mask = template.Mask, Hand = template.Hand, Name = TreasureCatalog.GradedName(template.Name, grade), LootGrade = grade,
            // An authored definition (the armoury's, 0.4.77) keeps its words, armour and damage.
            Authored = template.Authored, Text = template.Text, ArmourOverride = template.ArmourOverride,
            ExperienceBonus = template.ExperienceBonus, DamageLow = template.DamageLow, DamageHigh = template.DamageHigh,
        };
        item.TakeDefinitionFrom(template);
        // A piece of the armoury found as loot is a lower grade than the same piece crafted (ArmouryGameplay.FoundPercent).
        if (ArmouryOf(template) is { } found && FoundArmour(found) is > 0 and var foundArmour) item.ArmourOverride = foundArmour;
        AttachTreasureProperty(item, grade);
        return item;
    }

    /// <summary>
    /// Treasure in a grade carries one 2002 treasure property its kind can hold (0.5.3, <see cref="RetailItemProperties"/>): a
    /// weapon's damage, speed or vigor cost, a shield's armour or vigor cost, armour's armour, at the grade's tier, and is named
    /// after it in the game's own words ("Fine Leather Jerkin of Durability"). Jewelry and authored pieces carry none.
    /// </summary>
    private void AttachTreasureProperty(SavedItem item, int grade)
    {
        if (grade <= 0 || item.Authored || _world is null) return;
        var families = RetailItemProperties.FamiliesFor(item);
        if (families.Length == 0) return;
        if (_world.Population.ItemProperties.Roll(families[Random.Shared.Next(families.Length)], RetailItemProperties.TierOfGrade(grade), Random.Shared)
            is not { } property) return;
        item.Property = property;
        item.Name = $"{item.Name} {property.Title}";
    }

    /// <summary>For the tests (@treasure always): every kill drops treasure.</summary>
    private bool _treasureAlways;
    /// <summary>For the tests (@treasure always GRADE): every treasure in that grade (-1: rolled).</summary>
    private int _treasureGrade = -1;

    /// <summary>
    /// Treasure for a kill (Kingsland's rule): 30% plus 1% a level of the creature (at most 65%), one grade better and twice
    /// for a dungeon's warden, once for sure for a world event's creature; a community event with more loot doubles it.
    /// </summary>
    private IEnumerable<SavedItem> RollTreasure(WorldActor actor, SavedCharacter owner)
    {
        var treasure = _world!.Population.Treasure;
        if (treasure.BaseItems == 0) yield break;
        var warden = actor.WardenOf is not null;
        var chance = _treasureAlways || warden || actor.Temporary ? 1.0 : Math.Min(0.65, 0.30 + actor.Level / 100.0);
        var count = (warden ? 2 : 1) * Math.Max(1, CommunityLoot());
        for (var i = 0; i < count; i++)
        {
            if (Random.Shared.NextDouble() >= chance) continue;
            if (treasure.Roll(actor.Level, owner, warden ? 1 : 0, Random.Shared) is { } rolled) yield return CorpseItem(rolled.Item, _treasureGrade >= 0 ? _treasureGrade : rolled.Grade);
        }
    }

    private void RemoveCorpseLoot(ulong id)
    {
        _corpseLoot.Remove(id, out var reward);
        foreach (var client in _clients.Values)
        {
            var owner = reward is not null && client.Playing?.Id == reward.Owner;
            // The items taken from it that the game still has (TakenLootSeconds): they go with their corpse, never after it, even when
            // all its loot was taken (its loot entry is gone then).
            var taken = client.LootTakenFrom.Where(pair => pair.Value == id).Select(pair => pair.Key).ToArray();
            if (!owner && taken.Length == 0) continue;
            // Its window first, only when it is open (a corpse that left the owner's view is not named to the game, Connection.Send),
            // then the items the game was sent (Connection.LootItems). Until 1.0.0 build 206 every item went first, under the open
            // window that still listed them (the game's window handlers call methods of the objects they show: ac2client+0x3F72D),
            // and items the game never had were destroyed too.
            if (client.OpenLoot == id) client.Send(Script2002.ClosedLoot(id));
            if (owner)
                foreach (var item in reward!.Items)
                    if (client.LootItems.Remove(item.Id)) client.Send(DestroyObject(item.Id));
            foreach (var item in taken)
            {
                client.LootTakenFrom.Remove(item);
                if (client.LootDestroyAt.Remove(item)) client.Send(DestroyObject(item));
            }
        }
    }

    /// <summary>When the last item taken from this corpse may go from the games (0: none is waiting).</summary>
    private float TakenLootDue(ulong corpse)
    {
        var due = 0f;
        foreach (var client in _clients.Values)
            foreach (var (item, from) in client.LootTakenFrom)
                if (from == corpse && client.LootDestroyAt.TryGetValue(item, out var at)) due = Math.Max(due, at);
        return due;
    }

    private void OpenCorpse(Connection client, WorldActor actor)
    {
        if (client.Playing is not { } character || character.Health == 0)
        { client.Send(Script2002.Chat("You must be alive to loot a creature.")); return; }
        if (actor.Health != 0 || WorldPopulation.Distance(Position(character), actor.At) > 4)
        { client.Send(Script2002.Chat("Move within four meters of a defeated creature to loot it.")); return; }
        // Every corpse opens its square loot window, also with nothing in it for this player: none dropped, all taken, or the
        // loot is the killer's or the owner's (0.4.53, your "corpses even with 0 loot must be able to show a square loot window").
        // The 2002 game opens the window for any reply with status 0 (CInventorySystem fn 0xF calls CContainer::Open_Done).
        _corpseLoot.TryGetValue(actor.Id, out var reward);
        var yours = reward is not null && reward.Owner == character.Id;
        var items = yours ? reward!.Items : [];
        foreach (var item in items) { client.Send(Script2002.CorpseItem(actor, item)); client.LootItems.Add(item.Id); }
        client.Send(Script2002.OpenedLoot(actor.Id, items.Select(item => item.Id)));
        if (items.Count > 0) return;
        client.Send(reward is null || yours ? Script2002.Chat("This corpse has no items left.", 8)
            : _deathCorpses.TryGetValue(actor.Id, out var owner) ? Script2002.Chat($"Only {owner.Name} can take what lies in this corpse.", 8)
            : Script2002.Chat("This creature has no loot available to you."));
    }

    /// <summary>
    /// How long a taken corpse item stays in the game before it is destroyed (its late clicks answered meanwhile). The game answers a
    /// use by name, and a use of an object it has already freed crashes its script engine (ac2client.exe+0x3F72D). 3 s from 1.0.4 to
    /// 1.0.6: too short, for the game queues double-clicks while it is busy and sends them on in a burst (07:11 on 5 December: 57 uses
    /// of one sword, 13 s late), and the crash came back at 13:41 that day, after a gang of six Cutter Beetles and four items taken from
    /// their corpses. 30 s since build 220; its corpse waits for it (no respawn before), and while the game has it selected or in its
    /// examine panel it stays on.
    /// </summary>
    private const float TakenLootSeconds = 30;

    /// <summary>Destroys the taken corpse items whose time is over, unless the game still has one selected or examined.</summary>
    private void TickTakenLoot(Connection client, float elapsed)
    {
        foreach (var (id, at) in client.LootDestroyAt.ToArray())
            if (elapsed >= at && id != client.ClientSelection && id != client.Examined)
            { client.LootDestroyAt.Remove(id); client.LootTakenFrom.Remove(id); client.Send(DestroyObject(id)); }
    }

    private bool UseCorpseItem(Connection client, ulong itemId, ulong useTarget)
    {
        if (itemId >> 48 != 0x8191) return false;
        var character = client.Playing!;
        var corpse = _corpseLoot.FirstOrDefault(pair => pair.Value.Items.Any(item => item.Id == itemId));
        if (corpse.Value is null)
        {
            // Finished by name only while the game still has the object (taken a moment ago, or listed): an answer naming one it has
            // freed is what crashed it (ac2client.exe+0x3F72D, TakenLootSeconds).
            if (client.LootDestroyAt.ContainsKey(itemId) || client.LootItems.Contains(itemId))
                client.Send(Script2002.ItemUsed(character.Id, itemId, useTarget));
            else Log.Info($"{character.Name} used corpse item 0x{itemId:X16} after the game was told it was gone; the use is not answered by name.");
            client.Send(Script2002.Chat("That corpse item is no longer available."));
            return true;
        }
        var source = (uint)corpse.Value.Items.FindIndex(item => item.Id == itemId);
        var target = (uint)character.Items.Count(item => item.Equipped == 0);
        // A double-click sends UsageDesc instead of InvMoveDesc. Supply the same checked move completion, then finish
        // the use while the old corpse object still exists so the game can clear its busy state.
        HandleLootRequest(client, new LootRequest(0x820E0036, corpse.Key, character.Id, itemId) {
            SourceSlot = source, TargetSlot = target, UseTarget = useTarget,
            MoveData = Script2002.CorpsePickup(character.Id, corpse.Key, itemId, source, target, client.LegionsClient)
        });
        return true;
    }

    private void HandleLootRequest(Connection client, LootRequest request)
    {
        if (HandleShopWindowRequest(client, request)) return; // the open shop window: a take buys (ShopWindowGameplay.cs)
        if (HandleBenchWindowRequest(client, request)) return; // the open crafting bench: a take crafts (CraftBenchWindow.cs)
        if (request.Function == 0x820E0047)
        { client.Send(Script2002.ClosedLoot(request.Container)); return; }
        if (request.Function == 0x820E006C)
        { client.Send(Script2002.Chat("Transmuting corpse loot is not implemented.")); return; }
        // A forge's open request (it is a container to the game since 0.4.91): its crafting bench (CraftBenchWindow.cs).
        if (request.Function == 0x820E000C && _forges.Contains(request.Container) && client.Visible.Contains(request.Container) &&
            _world?.Population.Actors.TryGetValue(request.Container, out var openedForge) == true)
        { UseForge(client, openedForge); return; }
        // A treasure chest's open request (TreasureChestGameplay.cs): filled for its opener, then its window as a corpse's.
        if (request.Function == 0x820E000C && IsChest(request.Container) && client.Visible.Contains(request.Container) &&
            _world?.Population.Actors.TryGetValue(request.Container, out var chest) == true)
        { OpenChest(client, chest); return; }
        // The game's own open request for any corpse in reach: its window, with what this player may take (OpenCorpse).
        if (request.Function == 0x820E000C && client.Playing is { Health: > 0 } opening &&
            client.Visible.Contains(request.Container) && _world?.Population.Actors.TryGetValue(request.Container, out var corpse) == true &&
            (corpse.IsCreature || _deathCorpses.ContainsKey(corpse.Id)) && corpse.Health == 0 && WorldPopulation.Distance(Position(opening), corpse.At) <= 4)
        { OpenCorpse(client, corpse); return; }
        if (client.Playing is not { } character || character.Health == 0 || request.Player != 0 && request.Player != character.Id ||
            !_corpseLoot.TryGetValue(request.Container, out var reward) || reward.Owner != character.Id ||
            !_world!.Population.Actors.TryGetValue(request.Container, out var actor) || actor.Health != 0 ||
            !client.Visible.Contains(request.Container) || WorldPopulation.Distance(Position(character), actor.At) > 4)
        { RejectLoot(client, request, "This loot request is no longer valid."); return; }

        if (request.Function == 0x820E000C)
        {
            foreach (var item in reward.Items) { client.Send(Script2002.CorpseItem(actor, item)); client.LootItems.Add(item.Id); }
            client.Send(Script2002.OpenedLoot(actor.Id, reward.Items.Select(item => item.Id)));
            return;
        }

        var pending = request.Item is { } itemId
            ? reward.Items.Where(item => item.Id == itemId).ToArray()
            : reward.Items.ToArray();
        if (pending.Length == 0)
        { RejectLoot(client, request, "There is no loot left in this container."); return; }
        if (request.MoveData is not null && (request.SourceSlot >= reward.Items.Count || reward.Items[(int)request.SourceSlot].Id != request.Item))
        { RejectLoot(client, request, "The corpse contents have changed. Open it again before taking the item."); return; }

        var collected = 0;
        foreach (var item in pending)
        {
            if (character.Items.Count(candidate => candidate.Equipped == 0) >= Backpack.Capacity)
            { RejectLoot(client, request, "Your backpack is full. The remaining loot stays on the creature."); break; }
            var owned = new SavedItem {
                Id = NextCharacterItemId(character), Entity = item.Entity, Visual = item.Visual,
                Implement = item.Implement, Mask = item.Mask, Hand = item.Hand, Name = item.Name,
                Quest = item.Quest, Quantity = item.Quantity, CraftedRecipe = item.CraftedRecipe,
                CraftedBy = item.CraftedBy, CraftQuality = item.CraftQuality, LootGrade = item.LootGrade, Authored = item.Authored, Text = item.Text, ArmourOverride = item.ArmourOverride, ExperienceBonus = item.ExperienceBonus, PartLevel = item.PartLevel, BountyXp = item.BountyXp, DamageLow = item.DamageLow, DamageHigh = item.DamageHigh
            };
            owned.TakeDefinitionFrom(item);
            owned.CopyCraftStateFrom(item);
            var packSlot = request.MoveData is null ? character.Items.Count(candidate => candidate.Equipped == 0)
                : (int)Math.Min(request.TargetSlot, (uint)character.Items.Count(candidate => candidate.Equipped == 0));
            character.Items.Add(owned);
            if (owned.Quest != 0 && character.ActiveHunts.ContainsKey(owned.Quest) &&
                _world?.Population.HuntQuests.FirstOrDefault(q => q.Id == owned.Quest) is { } collectQuest)
                UpdateJournal(client, collectQuest);
            ExcavationItemTaken(client, character, owned); // a seal fragment of the Old Cragstone Excavation (CragstoneExcavation.cs)
            if (request.MoveData is not null) PutInBag(character, owned, packSlot);
            reward.Items.Remove(item);
            _characters.Save();
            client.Send(Script2002.Item(character, owned));
            // The client's MoveItem_Done removes the original from the corpse list and adds splitItemID to the pack.
            // The new object must exist before that call; the original must still exist until the call has run.
            if (request.MoveData is not null) client.Send(Script2002.LootMoved(request, owned, (uint)packSlot));
            if (request.UseTarget is { } target) client.Send(Script2002.ItemUsed(character.Id, item.Id, target));
            // The window without it first, then the corpse's copy destroyed (only when the game was sent it): a take of everything
            // (no MoveData) leaves the item in the window's list until this update, and the destroy went before it until build 206.
            var remaining = reward.Items.Select(left => left.Id).ToArray();
            client.Send(remaining.Length == 0 ? Script2002.ClosedLoot(request.Container) : Script2002.OpenedLoot(request.Container, remaining));
            // The corpse's copy goes a few seconds later (1.0.4): a third click of a triple-click used it while the take destroyed it, and
            // the game's script engine crashed answering a use of a gone object (ac2client.exe+0x3F72D, your Reedshark Runt loot, 4 December
            // 23:03). Until then a late click is answered as any click on a taken item ("no longer available").
            if (client.LootItems.Remove(item.Id)) { client.LootDestroyAt[item.Id] = Elapsed + TakenLootSeconds; client.LootTakenFrom[item.Id] = request.Container; }
            Log.Info($"{character.Name} took {owned.Name} from 0x{request.Container:X16} ({(request.MoveData is null ? "take all" : request.UseTarget is null ? "dragged" : "double-click")}).");
            collected++;
        }
        if (collected > 0)
        {
            if (request.MoveData is null) RefreshPack(client, character);
            client.Send(Script2002.Chat(collected == 1 ? "Loot collected." : $"Collected {collected} loot items." , 8));
        }
        if (reward.Items.Count == 0) { _corpseLoot.Remove(request.Container); EmptiedDeathCorpse(request.Container); }
    }

    private static void RejectLoot(Connection client, LootRequest request, string reason)
    {
        if (request.MoveData is not null) client.Send(Script2002.LootMoved(request, error: 1032));
        if (request.UseTarget is { } target) client.Send(Script2002.ItemUsed(client.Playing!.Id, request.Item!.Value, target));
        client.Send(Script2002.Chat(reason));
    }

    private static ulong NextCharacterItemId(SavedCharacter character)
    {
        // Keep a saved high-water mark: consuming the last stack must not let its crafted replacement reuse the dead
        // object's identity and lifetime stamp. Older saves start after their highest existing starter-style identity.
        var sequence = Math.Max(character.NextItemSequence, character.Items.Concat(character.GroundItems.Select(d => d.Item))
            .Select(item => item.Id & 0xFF).DefaultIfEmpty(0UL).Max() + 1);
        while (sequence <= byte.MaxValue)
        {
            var id = 0x8180000000000000UL | ((character.Id & 0xFFFFFFFFUL) << 8) | sequence;
            if (character.Items.All(item => item.Id != id) && character.GroundItems.All(drop => drop.Item.Id != id))
            { character.NextItemSequence = sequence + 1; return id; }
            sequence++;
        }
        ulong fallback;
        do fallback = 0x8130000000000000UL | (ulong)Random.Shared.NextInt64(1, 1L << 48);
        while (character.Items.Any(item => item.Id == fallback) || character.GroundItems.Any(drop => drop.Item.Id == fallback));
        return fallback;
    }
}
