using System.Text.Json;

namespace MODAC2.Server;

internal sealed class SavedDeathCorpse
{
    public ulong Id { get; set; }
    public Placement Position { get; set; } = null!;
    public byte[] Appearance { get; set; } = [];
    public List<SavedItem> Items { get; set; } = new();
}

internal sealed partial class GameServer
{
    internal const string DeathSigilName = "Death Sigil";
    internal const uint DeathSigilOffer = 0x4F000001, DeathSigilPrice = 30, DeathSigilStock = 50;
    private readonly Dictionary<ulong, SavedCharacter> _deathCorpses = new();
    internal static bool IsDeathSigil(SavedItem item) => item.Authored && item.Entity == VaultGlyphs.GlyphEntity && item.Name == DeathSigilName;

    private void ActivateDeathSigils()
    {
        if (_world?.Population.Glyphs.Template is not { } jewel) return;
        var sigil = new SavedItem { Entity = jewel.Entity, Visual = jewel.Visual, Icon = jewel.Icon, Hand = 1, Mask = 0,
            Name = DeathSigilName, Authored = true, Text = "Carry this sigil in your pack. One is consumed on death, preserving your equipment and vitae." };
        _world.Population.ItemTemplates[DeathSigilOffer] = sigil;
        foreach (var vendor in _world.Population.Actors.Values.Where(a => a.StoreOffers.Count > 0))
            vendor.StoreOffers.Add(new StoreOffer(DeathSigilOffer, DeathSigilPrice, DeathSigilName, DeathSigilStock));
    }

    private void RestoreDeathCorpses()
    {
        if (_world is null) return;
        _nextCorpseItem = Math.Max(_nextCorpseItem, _characters.All.SelectMany(c => c.DeathCorpses).SelectMany(c => c.Items)
            .Select(i => i.Id & 0x0000FFFFFFFFFFFFUL).DefaultIfEmpty(0UL).Max());
        foreach (var owner in _characters.All)
            foreach (var corpse in owner.DeathCorpses.Where(c => c.Items.Count > 0 && c.Position is not null))
            {
                HydrateItems(new SavedCharacter { Items = corpse.Items });
                PlaceDeathCorpse(owner, corpse);
            }
    }

    /// <summary>
    /// Attunes a character's starting weapons (copies of its species' three) and the Hollow Crown (0.4.53, your "the first 3
    /// weapons started with, and the Hollow Crown, attuned/bonded"), for characters made before attunement: they then stay with
    /// their owner at death and cannot be given away.
    /// </summary>
    /// <summary>The weapon a character was made to start with (StartingRoll.Weapon): the native retail starter record for its species.</summary>
    private SavedItem? StartingWeapon(SavedCharacter character, string kind)
    {
        if (_world is null) return null;
        var own = _world.Population.Weapons.GetValueOrDefault(character.Species) ?? [];
        return own.FirstOrDefault(w => w.Entity == KitWeapon(character.Species, kind));
    }

    private void AttuneStartingItems(SavedCharacter character)
    {
        var starters = _world?.Population.Weapons.TryGetValue(character.Species, out var weapons) == true
            ? weapons.Select(w => w.Entity).ToHashSet() : [];
        // A plain copy of a starting weapon (also one recovered from a corpse, which has a new identity), not treasure or crafted
        // work of the same kind; an authored piece only when it is the Hollow Crown (other authored pieces, such as a quest-made
        // blade, keep their own rules).
        foreach (var item in character.Items.Where(i => !i.Bonded))
            if (!item.Authored && item.LootGrade == 0 && item.CraftedRecipe == 0 && starters.Contains(item.Entity) ||
                item.Authored && item.Name == "Hollow Crown") item.Bonded = true;
    }

    private void PlaceDeathCorpse(SavedCharacter owner, SavedDeathCorpse corpse)
    {
        _deathCorpses[corpse.Id] = owner;
        _corpseLoot[corpse.Id] = new PendingCorpseLoot(owner.Id, corpse.Items);
        _world!.Population.Add(new WorldActor { Id = corpse.Id, Entity = 0x47001109, Type = 0x20103,
            Visual = MODAC2.Server.Appearance.Find(owner.Species, owner.Sex)!.Visual, NpcVisual = corpse.Appearance,
            At = corpse.Position, SpawnAt = corpse.Position, Name = $"Corpse of {owner.Name}", Health = 0, Maximum = 1,
            Mode = DeadMode, Description = corpse.Items.Count > 0 ? "Your worn equipment can be recovered here. Only its owner can take it."
                : "It holds nothing: attuned equipment stays with its owner." });
    }

    /// <summary>True when a carried sigil also protects this death's vitae.</summary>
    private bool DropDeathEquipment(Connection client, SavedCharacter character)
    {
        if (_world is null) return false;
        var sigil = character.Items.FirstOrDefault(i => i.Equipped == 0 && IsDeathSigil(i) && i.Quantity > 0);
        if (sigil is not null)
        {
            if (sigil.Quantity > 1) sigil.Quantity--;
            else character.Items.Remove(sigil);
            _characters.Save();
            // The game hears of the change after Resurrect (FlushDeathChanges): changing its inventory while it plays the death
            // and holds the interface lock left it frozen after resurrection (0.4.48, your "after death, the player is froze").
            client.PendingDeathRemovals.Add((sigil.Id, sigil.InstanceFor(character)));
            if (character.Items.Contains(sigil))
            { sigil.Instance = sigil.InstanceFor(character) == ushort.MaxValue ? (ushort)1 : (ushort)(sigil.InstanceFor(character) + 1); client.PendingDeathItems.Add(sigil.Id); }
            client.PendingDeathInitialize = true;
            client.Send(Script2002.Chat("A Death Sigil was consumed. Your equipment and vitae are protected.", 8));
            LeaveEmptyCorpse(client, character);
            return true;
        }
        // Attuned items (the starting weapons, the Hollow Crown) stay worn: no corpse takes them (0.4.53).
        var worn = character.Items.Where(i => i.Equipped != 0 && !i.Bonded).ToArray();
        if (worn.Length == 0)
        {
            if (character.Items.Any(i => i.Equipped != 0)) client.Send(Script2002.Chat("Your attuned equipment stays with you.", 8));
            LeaveEmptyCorpse(client, character);
            return false;
        }
        var corpse = new SavedDeathCorpse { Id = NewDeathCorpseId(),
            Position = DeathCorpseSpot(Position(character)), Appearance = MODAC2.Server.Appearance.VisualDesc(character, crown: false) }; // seen by anyone
        foreach (var item in worn)
        {
            var dropped = JsonSerializer.Deserialize<SavedItem>(JsonSerializer.Serialize(item))!;
            dropped.Id = 0x8191000000000000UL | (++_nextCorpseItem & 0x0000FFFFFFFFFFFFUL);
            dropped.Equipped = 0; dropped.TakeDefinitionFrom(item);
            corpse.Items.Add(dropped); character.Items.Remove(item);
        }
        character.DeathCorpses.Add(corpse);
        _characters.Save(); // removal and recoverable items share the same durable transaction
        foreach (var item in worn)
        {
            // Others see the gear leave at once; the dying player's own game only after Resurrect (FlushDeathChanges), since
            // destroying the weapon in its hand and resetting its inventory mid-death left the game frozen after resurrection.
            client.PendingDeathRemovals.Add((item.Id, item.InstanceFor(character)));
            client.PendingDeathWorn.Add((item, item.Equipped));
            foreach (var peer in _clients.Values.Where(p => p != client && p.Visible.Remove(item.Id))) peer.Send(DestroyObject(item.Id, item.InstanceFor(character)));
        }
        client.PendingDeathInitialize = true;
        PlaceDeathCorpse(character, corpse);
        foreach (var peer in _clients.Values.Where(p => p.SceneReady && p != client)) RefreshScene(peer);
        client.Send(Script2002.Chat($"Your {worn.Length} worn item(s) remain in your corpse. Return after resurrection to recover them. Your backpack and pyreal are kept.", 8));
        return false;
    }

    /// <summary>
    /// After Resurrect (alive, unlocked, moved): the inventory changes of the death reach the player's own game: the dropped
    /// gear or the consumed sigil leave it, the pack is refreshed, and the corpse is shown where they fell.
    /// </summary>
    private void FlushDeathChanges(Connection client, SavedCharacter character)
    {
        if (client.PendingDeathRemovals.Count == 0 && client.PendingDeathItems.Count == 0 && !client.PendingDeathInitialize) return;
        // Each worn piece the corpse took is first taken off in the game's own lists, as when you take it off yourself (its unequip
        // acknowledgement; a weapon out of the hand first), and only then removed. Removed while still on the paperdoll, its slot
        // kept the item's hourglass and the game its look (1.0.1: the real game after deaths that took a Padded Jacket and a
        // Broadsword; your "the icons in the game don't update fast enough for equipment").
        var packCount = (uint)character.Items.Count(i => i.Equipped == 0);
        foreach (var (item, slot) in client.PendingDeathWorn)
        {
            if (slot == 0) continue;
            var hand = Apparel.IsHand(slot);
            if (hand) client.Send(Script2002.DeParent(character, item));
            var otherHands = hand ? character.Items.Where(i => i.Equipped != 0).Aggregate(0u, (mask, i) => mask | (i.Equipped & 0xC0u)) & ~slot : 0u;
            client.Send(Script2002.HandEquipment(character.Id, item, slot, otherHands, equipped: false, packCount, words: client.EquipWords));
        }
        foreach (var (id, instance) in client.PendingDeathRemovals)
        {
            client.Send(Script2002.ItemRemoved(id));
            client.Send(DestroyObject(id, instance));
            client.Visible.Remove(id);
        }
        foreach (var id in client.PendingDeathItems)
            if (character.Items.FirstOrDefault(i => i.Id == id) is { } item) client.Send(Script2002.Item(character, item));
        if (client.PendingDeathInitialize) client.Send(Script2002.Initialize(character));
        // The body drawn again without the gear the corpse took, for its owner and everyone who sees it (1.0.0 build 206): until then
        // the death left it drawn, a robe that was in the corpse still on the body (your "armors stay on appearance that is not in
        // the inventory", 4 December 15:31).
        var gearLeft = client.PendingDeathRemovals.Count > 0;
        client.PendingDeathRemovals.Clear(); client.PendingDeathWorn.Clear(); client.PendingDeathItems.Clear(); client.PendingDeathInitialize = false;
        if (gearLeft) SendBodyAppearance(client);
        RefreshScene(client);
    }

    /// <summary>How far apart corpses lie, in metres: a body's length.</summary>
    private const float CorpseSpacing = 1.5f;

    /// <summary>
    /// Where a new death corpse lies (1.0.1, your "the corpses are on top of each other"): where its owner fell when nothing lies
    /// there, else the nearest spot on the ground a body's length from every corpse already lying near (another death corpse or a
    /// fallen creature), on rings around the fall. Indoors it keeps the room; where no spot is free it lies where its owner fell.
    /// </summary>
    private Placement DeathCorpseSpot(Placement fell)
    {
        if (_world is null) return fell;
        var lying = _world.Population.Actors.Values
            .Where(actor => (_deathCorpses.ContainsKey(actor.Id) || actor.Health == 0 && !actor.IsNpc) && actor.At is not null)
            .Select(actor => actor.At).Where(at => WorldPopulation.GroundDistance(fell, at) < CorpseSpacing * 5).ToList();
        bool Free(Placement at) => lying.All(other => WorldPopulation.GroundDistance(at, other) >= CorpseSpacing);
        if (Free(fell)) return fell;
        for (var ring = 1; ring <= 3; ring++)
            for (var step = 0; step < 8; step++)
            {
                var angle = step * MathF.PI / 4 + ring * 0.4f;
                var (cell, x, y) = OutdoorGrid.Offset(fell.Cell, fell.X, fell.Y, MathF.Cos(angle) * CorpseSpacing * ring, MathF.Sin(angle) * CorpseSpacing * ring);
                if (_world.Population.Surfaces.NearestGround(fell with { Cell = cell, X = x, Y = y }) is not { } spot) continue;
                if (!OutdoorGrid.IsOutdoor(fell.Cell) && spot.Cell != fell.Cell || MathF.Abs(spot.Z - fell.Z) > 2f ||
                    WorldPopulation.GroundDistance(fell, spot) > CorpseSpacing * (ring + 1)) continue; // not another room, ledge or floor
                spot = spot with { Heading = fell.Heading };
                if (Free(spot)) return spot;
            }
        return fell;
    }

    private static ulong NewDeathCorpseId() => 0x8140DD0000000000UL | (ulong)Random.Shared.NextInt64(1, 1L << 40);

    /// <summary>How long a corpse that holds nothing lies where its owner fell, in seconds (Kingsland's rule).</summary>
    internal const float EmptyCorpseSeconds = 180;
    /// <summary>Corpses that hold nothing, with the time each one goes; they are not saved.</summary>
    private readonly Dictionary<ulong, float> _emptyCorpseEnds = new();

    /// <summary>
    /// A death that leaves nothing behind (all worn gear attuned, or a Death Sigil spent) still leaves a corpse, for
    /// <see cref="EmptyCorpseSeconds"/>, and it opens an empty loot window like any other (0.4.53, your "corpses even with 0 loot
    /// must be able to show a square loot window"). One at a time: a newer one replaces it.
    /// </summary>
    private void LeaveEmptyCorpse(Connection client, SavedCharacter character)
    {
        if (_world is null) return;
        foreach (var old in _emptyCorpseEnds.Keys.Where(id => _deathCorpses.TryGetValue(id, out var owner) && owner.Id == character.Id).ToArray())
        { _emptyCorpseEnds.Remove(old); FinishDeathCorpse(old); }
        var corpse = new SavedDeathCorpse { Id = NewDeathCorpseId(), Position = DeathCorpseSpot(Position(character)),
            Appearance = MODAC2.Server.Appearance.VisualDesc(character, crown: false) };
        PlaceDeathCorpse(character, corpse);
        _emptyCorpseEnds[corpse.Id] = Elapsed + EmptyCorpseSeconds;
        foreach (var peer in _clients.Values.Where(p => p.SceneReady && p != client)) RefreshScene(peer);
    }

    /// <summary>Takes away the empty corpses whose time is up.</summary>
    private void TickEmptyCorpses(float elapsed)
    {
        foreach (var id in _emptyCorpseEnds.Where(p => elapsed >= p.Value).Select(p => p.Key).ToArray())
        { _emptyCorpseEnds.Remove(id); FinishDeathCorpse(id); }
    }

    /// <summary>
    /// A death corpse whose last item was just taken: its saved record goes now (nothing can be taken twice), the corpse itself a little
    /// later, after the items taken from it (build 220: until then it went at once, and the item just taken with it, so a late click on
    /// it was answered by name for an object the game had freed: ac2client.exe+0x3F72D, LootGameplay.TakenLootSeconds).
    /// </summary>
    private void EmptiedDeathCorpse(ulong id)
    {
        if (!_deathCorpses.TryGetValue(id, out var owner)) { FinishDeathCorpse(id); return; }
        owner.DeathCorpses.RemoveAll(c => c.Id == id);
        _characters.Save();
        _emptyCorpseEnds[id] = Elapsed + TakenLootSeconds + 1;
    }

    private void FinishDeathCorpse(ulong id)
    {
        _emptyCorpseEnds.Remove(id);
        if (!_deathCorpses.Remove(id, out var owner)) return;
        owner.DeathCorpses.RemoveAll(c => c.Id == id);
        _characters.Save();
        RemoveEventCreature(id);
    }

    private void RemoveDeathCorpses(ulong owner)
    {
        foreach (var id in _deathCorpses.Where(p => p.Value.Id == owner).Select(p => p.Key).ToArray())
        { _deathCorpses.Remove(id); _emptyCorpseEnds.Remove(id); RemoveEventCreature(id); }
    }
}
