// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Treasure chests in dungeons and vaults (0.4.74, your "Treasure chests in dungeons and vaults"). The 2002 data has the game's own
/// chests (type 0x103: Tier 1 to Tier 8 Chest, 0x47001399 to 0x470013A0, Human, Lugian and Tumerok chests, the Ornate Chest, the
/// Chest of the Tyrant), none of them placed by the captures. Kingsland stands one beside every dungeon's warden, its tier by the
/// dungeon's level (1 + level / 8, at most 8), and one beside every vault's shard. Opened (the game's own open request on a
/// double-click, or a use), a full chest rolls Kingsland's treasure in its tier's grade (2 to 4 pieces) and pyreals for whoever opened
/// it, shown in the loot window as a corpse's are; it fills again <see cref="ChestRefillMinutes"/> minutes after it was opened.
/// </summary>
internal sealed partial class GameServer
{
    internal const uint ChestType = 0x103;
    private const uint FirstTierChest = 0x47001399, TierChestVisual = 0x1F000029;
    private const ulong FirstChestId = 0x8140000000F10001;
    internal const float ChestRefillMinutes = 30;
    private readonly Dictionary<ulong, (uint Tier, uint Level, float FullAt)> _chests = new();

    internal bool IsChest(ulong id) => _chests.ContainsKey(id);

    private void PlaceTreasureChests()
    {
        if (_world is null) return;
        var population = _world.Population;
        var id = FirstChestId;
        var places = new List<(Placement At, uint Level, string Where)>();
        foreach (var (landblock, warden) in _wardens)
            places.Add((warden.SpawnAt, warden.Level, population.DungeonList.FirstOrDefault(d => d.Landblock == landblock)?.Name ?? $"0x{landblock:X4}"));
        foreach (var shard in population.Shards.All)
            places.Add((shard.Actor.At, Math.Max(1u, shard.Vault.Entrance?.RequiredLevel ?? 10), shard.Name));
        foreach (var (at, level, where) in places)
        {
            var tier = (uint)Math.Clamp(1 + level / 8, 1, 8);
            // Two metres to one side of it, on the floor it stands on (indoors a room's own coordinates).
            var spot = at with { X = at.X + 2f, Heading = 0 };
            var ground = population.Surfaces.NearestGround(spot) is { } floor && floor.Cell == at.Cell ? floor : spot;
            population.Add(new WorldActor
            {
                Id = id, Entity = FirstTierChest + tier - 1, Visual = TierChestVisual, Type = ChestType, Name = $"Tier {tier} Chest",
                At = ground, SpawnAt = ground, Scale = 1, Level = level, Maximum = 1, Health = 0,
                Description = $"A tier {tier} treasure chest of {where}. Double-click to open it; it fills again {ChestRefillMinutes:0} minutes after it is opened.",
            });
            _chests[id] = (tier, level, 0);
            id++;
        }
        Log.Info($"Treasure chests: {_chests.Count} placed ({_wardens.Count} beside dungeon wardens, {population.Shards.All.Count} beside vault shards), " +
                 $"tiers {(_chests.Count == 0 ? "-" : $"{_chests.Values.Min(c => c.Tier)} to {_chests.Values.Max(c => c.Tier)}")}; each fills again {ChestRefillMinutes:0} minutes after it is opened.");
    }

    /// <summary>A chest opened: full, it is filled for its opener (then the loot window, as a corpse's); empty, said so. True when it is a chest.</summary>
    private bool OpenChest(Connection client, WorldActor chest)
    {
        if (!_chests.TryGetValue(chest.Id, out var state) || client.Playing is not { Health: > 0 } character) return false;
        if (WorldPopulation.Distance(Position(character), chest.At) > 4)
        { client.Send(Script2002.Chat($"Move within four meters of the {chest.Name} to open it.")); return true; }
        var pending = _corpseLoot.TryGetValue(chest.Id, out var reward) && reward.Owner == character.Id && reward.Items.Count > 0;
        if (!pending)
        {
            if (Elapsed < state.FullAt)
            { client.Send(Script2002.Chat($"The {chest.Name} is empty. It fills again in {Math.Ceiling((state.FullAt - Elapsed) / 60):0} minute(s).", 8)); return true; }
            if (!UnlockOrderCache(client, character, chest)) return true; // the Old Cragstone Excavation's Order Cache wants an Emblem of Order
            var items = new List<SavedItem>();
            var treasure = _world!.Population.Treasure;
            var cache = _caches.Contains(chest.Id);
            if (chest.CraftLoot is { } fixedItems) items.AddRange(ChosenTreasure(fixedItems));
            else if (cache) items.AddRange(CacheItems(state.Level, character));
            else
            {
                for (var n = 0; n < 2 + (int)state.Tier / 3 && treasure.BaseItems > 0; n++)
                    if (treasure.Roll(state.Level, character, 0, Random.Shared) is { } rolled)
                        items.Add(CorpseItem(rolled.Item, (int)Math.Min(state.Tier, (uint)TreasureCatalog.MaximumGrade)));
                // Every chest also holds a piece of the armoury (ArmouryGameplay.cs, 0.4.77) for its opener's body.
                if (RollArmoury(state.Level, character) is { } piece) items.Add(CorpseItem(piece, 0));
            }
            var gold = chest.CraftLoot is not null ? 0 : cache ? 2 * (5 + state.Level) : state.Tier * (5 + state.Level);
            character.Gold = (uint)Math.Min(uint.MaxValue, (ulong)character.Gold + gold);
            _chests[chest.Id] = state with { FullAt = Elapsed + ChestRefillMinutes * 60 };
            if (chest.CraftLoot is not null) RemoveCorpseLoot(chest.Id);
            if (items.Count > 0) _corpseLoot[chest.Id] = new PendingCorpseLoot(character.Id, items);
            _characters.Save();
            Script2002.SendVitals(client, character);
            client.Send(Script2002.Chat($"You open the {chest.Name}: {gold} pyreals{(items.Count > 0 ? $" and {items.Count} piece(s) of {(cache ? "arms and armour" : "treasure")}" : "")}.", 8));
            Log.Info($"{character.Name} opened the {chest.Name} at cell 0x{chest.At.Cell:X8}: {gold} gold, {string.Join(", ", items.Select(i => i.Name))}.");
        }
        OpenCorpse(client, chest);
        return true;
    }
}
