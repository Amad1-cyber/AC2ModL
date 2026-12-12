// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.RegularExpressions;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// The Old Cragstone Excavation, revived (build 244, your "revive this quest; it currently is impaired"). The game's own quest
/// (QuestCragstoneExcavation, given by the Warder of Cragstone) stood in as "defeat the excavation's warden". Its own things are in the
/// installed data, unplaced: the Drudge Raider, Slinker and Prowler of the excavation, the Jagged, Sharp and Small Seal Fragments, the
/// quest recipe that fuses them (Fuse the Seal Fragments), the Cragstone Library Seal, the Cragstone Blueprints, the Emblem of Order and
/// the Order Cache, the Old Cragstone Library Portal and the Far Exit from Cragstone Excavation, and the Warder's lines for each step.
/// Where the retail game put them is not in the data, so Kingsland places them in the excavation's empty rooms:
/// <list type="bullet">
/// <item>Drudges in the northern rooms past the fountain room (the hub), most of them in its largest room; they carry the seal's three
/// fragments, each a different one, for whoever is on the quest (taking the first gives the quest recipe).</item>
/// <item>The fragments are fused with the recipe in the Craft tab (Quest Recipes), anywhere, or by double-clicking one of them; the seal,
/// double-clicked, opens the library to its user and to the fellows on the quest; it is used up.</item>
/// <item>The library portal stands in the western tunnel off the fountain room; it leads to the far end of the excavation, which no creature
/// holds, where the Cragstone Blueprints lie and the far exit leads out beside the excavation's way in.</item>
/// <item>The blueprints go back to the Warder; fellows on the quest near the Warder are done with the one who brings them. The reward: the
/// quest's experience and the Warder's blessing, skills recharging faster for a while.</item>
/// <item>The Order Cache, behind the largest room, opens for an Emblem of Order, which Drudge Raiders and Brave Crawlspace Vermin carry.</item>
/// </list>
/// The Warder's and the seal's words are read from the installed game's own text, not kept here.
/// </summary>
internal sealed partial class GameServer
{
    private const uint ExcavationBlock = 0x7097;
    private const uint JaggedFragment = 0x470015D9, SharpFragment = 0x470015DB, SmallFragment = 0x470015DD, LibrarySeal = 0x470015D4,
        CragstoneBlueprints = 0x470015B9, EmblemOfOrder = 0x4700156D, OrderCacheEntity = 0x4700154B;
    private const uint DrudgeProwler = 0x470015BB, DrudgeSlinker = 0x470015BC, DrudgeRaider = 0x470015D3, BraveCrawlspaceVermin = 0x47000F7E;
    private const uint FuseSealRecipe = 0x6F001F15;
    private const ulong ExcavationIds = 0x8140E70000000000UL;
    /// <summary><see cref="ActiveHunt.Stage"/> flags: the quest recipe was given; the library is open to the character.</summary>
    private const uint StageRecipe = 1, StageLibrary = 2;
    private const double FragmentChance = 0.4, EmblemChance = 0.15;
    private const float HasteMinutes = 20, HasteFactor = 0.8f, DrudgeRespawnSeconds = 120, ShareMetres = 40;
    private static readonly uint[] SealFragments = [JaggedFragment, SharpFragment, SmallFragment];

    /// <summary>Where things stand in the excavation (landblock 0x7097): each room's floor, as the engine's own floor survey finds it.</summary>
    private static readonly Dictionary<uint, (float X, float Y, float Z)> ExcavationRooms = new()
    {
        [0x103] = (-39.3f, 103.6f, 226.49f), [0x104] = (-45.8f, 136.3f, 222.01f), [0x105] = (-62.7f, 144.5f, 217.01f),
        [0x106] = (-77.8f, 146.8f, 212.40f), [0x107] = (-73.7f, 129.4f, 211.63f), [0x108] = (-54.7f, 109.6f, 226.63f),
        [0x113] = (-74.6f, 158.9f, 211.63f), [0x11A] = (-201.4f, 142.6f, 166.63f),
    };

    /// <summary>The Drudges: room, kind, and where in the room (metres from its floor point).</summary>
    private static readonly (uint Room, uint Kind, float Dx, float Dy)[] ExcavationDrudges =
    [
        (0x104, DrudgeRaider, -2, 2), (0x104, DrudgeRaider, 2, -2),
        (0x105, DrudgeRaider, -2, -1.5f), (0x105, DrudgeRaider, 2.5f, 1.5f),
        (0x106, DrudgeRaider, -3, 2), (0x106, DrudgeRaider, 3, 2), (0x106, DrudgeRaider, 0, -3), (0x106, DrudgeSlinker, 0, 3),
        (0x107, DrudgeRaider, -2, 1.5f), (0x107, DrudgeRaider, 2, -1.5f),
        (0x113, DrudgeSlinker, -2.5f, -1.5f), (0x113, DrudgeProwler, 2.5f, -1.5f), (0x113, DrudgeRaider, 0, -3),
    ];

    /// <summary>Kingsland's fight for each Drudge (the data gives none): health, damage, experience; the level is the data's own.</summary>
    private static readonly Dictionary<uint, (string Name, uint Level, uint Health, uint Damage, uint Xp)> DrudgeProfiles = new()
    {
        [DrudgeRaider] = ("Drudge Raider", 7, 300, 36, 28),
        [DrudgeSlinker] = ("Drudge Slinker", 12, 560, 56, 60),
        [DrudgeProwler] = ("Drudge Prowler", 14, 680, 64, 80),
    };

    private sealed class ExcavationSite
    {
        public required HuntQuest Quest;
        public required DungeonPortals.Dungeon Dungeon;
        public string Warder = "Warder of Cragstone";
        public WorldActor? LibraryPortal, FarExit, Blueprints, OrderCache;
        public readonly HashSet<ulong> Drudges = new();
        /// <summary>The Warder's and the seal's own lines, read from the installed game (local_English.dat).</summary>
        public Dictionary<string, string> Words = new();
    }
    private ExcavationSite? _excavation;

    private void PlaceCragstoneExcavation()
    {
        if (_world is null) return;
        var population = _world.Population;
        var quest = population.HuntQuests.FirstOrDefault(q => q.Kind == QuestGoal.Collect && q.ItemEntity == CragstoneBlueprints);
        var dungeon = population.DungeonList.FirstOrDefault(d => d.Landblock == ExcavationBlock);
        if (quest is null || dungeon is null) { Log.Info("Old Cragstone Excavation: not in this world (no quest, or no excavation)."); return; }
        var missing = new[] { JaggedFragment, SharpFragment, SmallFragment, LibrarySeal, CragstoneBlueprints, EmblemOfOrder }
            .Where(e => !population.ItemTemplates.ContainsKey(e)).ToArray();
        if (missing.Length > 0 || !population.Crafting.Recipes.ContainsKey(FuseSealRecipe))
        {
            Log.Warn($"Old Cragstone Excavation: the installed game lacks {(missing.Length > 0 ? string.Join(", ", missing.Select(e => $"0x{e:X8}")) : $"recipe 0x{FuseSealRecipe:X8}")}; the quest stays as it is.");
            return;
        }
        var site = new ExcavationSite { Quest = quest, Dungeon = dungeon };
        site.Warder = population.Actors.Values.FirstOrDefault(quest.From)?.Name ?? site.Warder;
        var kinds = new Dictionary<uint, (string Name, StringInfo? NativeName, uint Visual, uint Type, uint Level)>();
        try
        {
            using var portal = new DatReader(Path.Combine(_world.GameDirectory, "portal.dat"));
            using var language = new DatReader(Path.Combine(_world.GameDirectory, "local_English.dat"));
            var text = new DataText(language);
            site.Words = text.Lines(
                ("offer", 0x250016C8, 0x2AE6122C), ("journey", 0x250016C8, 0xF2AE9DAA), ("fragments", 0x250016C8, 0xF2B69DAA),
                ("seal", 0x250016C8, 0xF2BE9DAA), ("library", 0x250016C8, 0xF2869DAA), ("returned", 0x250016C8, 0xF28E9DAA),
                ("reward", 0x250016C8, 0xA3030C8E), ("next", 0x250016C8, 0xA3033C8E), ("resting", 0x250016C8, 0xA964FC6C),
                ("recipe", 0x250016DB, 0x912EFF1D), ("fixed", 0x250016DA, 0xE7E318D9),
                ("libraryPortal", 0x2500158C, 0xAF4EBAD0), ("farExit", 0x2500158C, 0x40684A62));
            foreach (var entity in new[] { DrudgeRaider, DrudgeSlinker, DrudgeProwler, OrderCacheEntity })
            {
                var id = new DataId(0x81000000 | (entity & 0xFFFFFF));
                if (!portal.contains(id)) continue;
                using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(id)));
                var quality = new CBaseQualities(reader);
                uint Stat(uint key) => quality.ints?.TryGetValue((IntStat)key, out var value) == true && value > 0 ? (uint)value : 0;
                var name = text.Name(quality.weenieDesc?.name);
                kinds[entity] = (name, name.Length > 0 ? quality.weenieDesc?.name : null, WorldPopulation.OwnVisual(portal, quality), Stat(0x14), Stat(0x12E));
            }
        }
        catch (Exception e) { Log.Warn($"Old Cragstone Excavation: the installed game's words and Drudges could not be read ({e.Message}); Kingsland's stand in."); }

        // A spot on a room's floor near its stand point. The nearest ground can lie far off in a big room (or on another
        // level of it), so a spot is kept only when it is where it was wanted: else a nearer one, else the stand point.
        Placement? Floor(uint room, float dx = 0, float dy = 0)
        {
            if (!ExcavationRooms.TryGetValue(room, out var at)) return null;
            var cell = (ExcavationBlock << 16) | room;
            var stand = new Placement(cell, at.X, at.Y, at.Z, 0);
            for (var share = 1f; share > 0.2f && (dx != 0 || dy != 0); share /= 2)
            {
                var wanted = stand with { X = at.X + dx * share, Y = at.Y + dy * share };
                if (population.Surfaces.NearestGround(wanted) is { } ground && ground.Cell == cell && MathF.Abs(ground.Z - at.Z) < 1.5f &&
                    MathF.Sqrt((ground.X - wanted.X) * (ground.X - wanted.X) + (ground.Y - wanted.Y) * (ground.Y - wanted.Y)) < 0.75f)
                    return ground;
            }
            return stand;
        }
        var next = 0UL;

        // The Drudges of the excavation, back a while after they fall.
        foreach (var (room, kind, dx, dy) in ExcavationDrudges)
        {
            if (Floor(room, dx, dy) is not { } at) continue;
            var profile = DrudgeProfiles[kind];
            var known = kinds.TryGetValue(kind, out var k) ? k : default;
            var drudge = new WorldActor
            {
                Id = ExcavationIds | ++next, Entity = kind, Visual = known.Visual != 0 ? known.Visual : 0x1F000036,
                Type = known.Type is var type and not 0 ? type : 0x1004F, At = at, SpawnAt = at, Scale = 1,
                Name = known.Name is { Length: > 0 } named ? named : profile.Name, NativeName = known.NativeName,
                Level = known.Level is var level and not 0 ? level : profile.Level, Maximum = profile.Health, Health = profile.Health,
                Damage = profile.Damage, Xp = profile.Xp, Perception = 10, Homesick = 20, RespawnSeconds = DrudgeRespawnSeconds,
            };
            if (!drudge.IsCreature) { drudge.Type = 0x1004F; }
            population.Add(drudge);
            site.Drudges.Add(drudge.Id);
        }

        // The library portal in the western tunnel off the fountain room, drawn as the excavation's own exit portal.
        var model = dungeon.Exit;
        if (Floor(0x108) is { } tunnel && Floor(0x11A) is { } library)
        {
            var arrival = population.Surfaces.NearestGround(library with { X = library.X + 1.5f }) is { } inside && inside.Cell == library.Cell ? inside : library;
            site.LibraryPortal = new WorldActor
            {
                Id = ExcavationIds | 0x100, Entity = model.Entity, Visual = model.Visual, Type = model.Type, Orientation = model.Orientation, Scale = model.Scale,
                At = tunnel, SpawnAt = tunnel, Destination = arrival, RequiredLevel = 1,
                Name = site.Words.GetValueOrDefault("libraryPortal", "Old Cragstone Library Portal"),
                Description = "The way into the Old Cragstone Library, sealed since before the Devastation. It opens for those who have used the library's seal.",
            };
            population.Add(site.LibraryPortal);
            // Its far end: the blueprints, and the way out beside the excavation's entrance.
            var outside = dungeon.LocalEntrance is { } entrance
                ? population.Surfaces.NearestGround(entrance.At with { X = entrance.At.X + 2.5f, Heading = 0 }) ?? entrance.At
                : model.Destination;
            if (outside is not null && Floor(0x11A, -2.5f, 2) is { } exitAt)
            {
                site.FarExit = new WorldActor
                {
                    Id = ExcavationIds | 0x101, Entity = model.Entity, Visual = model.Visual, Type = model.Type, Orientation = model.Orientation, Scale = model.Scale,
                    At = exitAt, SpawnAt = exitAt, Destination = outside, RequiredLevel = 1,
                    Name = site.Words.GetValueOrDefault("farExit", "Far Exit from Cragstone Excavation"),
                    Description = "Leads out of the Old Cragstone Library to the excavation's entrance.",
                };
                population.Add(site.FarExit);
            }
            var plans = population.ItemTemplates[CragstoneBlueprints];
            if (Floor(0x11A, 2.5f, -2) is { } shelf)
            {
                site.Blueprints = new WorldActor
                {
                    Id = ExcavationIds | 0x102, Entity = CragstoneBlueprints, Visual = plans.Visual, Type = 0, At = shelf with { Z = shelf.Z + 0.05f }, SpawnAt = shelf,
                    Scale = 1, Name = plans.Name, NativeName = plans.NativeName,
                    Description = "Old plans, left where the library's keepers sealed them away. Double-click to take them, once the library is open to you.",
                };
                population.Add(site.Blueprints);
            }
        }

        // The Order Cache at the back of the largest Drudge room.
        if (Floor(0x113, 0, 3) is { } back && kinds.TryGetValue(OrderCacheEntity, out var cache))
        {
            site.OrderCache = new WorldActor
            {
                Id = ExcavationIds | 0x103, Entity = OrderCacheEntity, Visual = cache.Visual != 0 ? cache.Visual : TierChestVisual, Type = ChestType,
                At = back, SpawnAt = back, Scale = 1, Level = 9, Maximum = 1, Health = 0,
                Name = cache.Name.Length > 0 ? cache.Name : "Order Cache", NativeName = cache.NativeName,
                Description = $"A locked cache of the Order. An Emblem of Order opens it; it fills again {ChestRefillMinutes:0} minutes after it is opened.",
            };
            population.Add(site.OrderCache);
            _chests[site.OrderCache.Id] = (2, 9, 0);
        }
        _excavation = site;
        Log.Info($"Old Cragstone Excavation: {site.Drudges.Count} Drudges in {ExcavationDrudges.Select(d => d.Room).Distinct().Count()} rooms; " +
                 $"{(site.LibraryPortal is null ? "no library portal" : "the library portal in 0x70970108, the library 0x7097011A")}" +
                 $"{(site.Blueprints is null ? "" : " (blueprints")}{(site.FarExit is null ? "" : ", far exit")}{(site.Blueprints is null ? "" : ")")}" +
                 $"{(site.OrderCache is null ? "" : "; the Order Cache in 0x70970113")}; the Warder's words from the installed game: {site.Words.Count} of 13; " +
                 $"quest 0x{quest.Id:X8} from the {site.Warder}.");
        static string Spot(WorldActor? a) => a is null ? "none" : $"0x{a.At.Cell:X8} ({a.At.X:0.0}, {a.At.Y:0.0}, {a.At.Z:0.0})";
        Log.Info($"Old Cragstone Excavation places: library portal {Spot(site.LibraryPortal)} -> {(site.LibraryPortal?.Destination is { } d ? $"0x{d.Cell:X8} ({d.X:0.0}, {d.Y:0.0}, {d.Z:0.0})" : "none")}; " +
                 $"far exit {Spot(site.FarExit)} -> {(site.FarExit?.Destination is { } o ? $"0x{o.Cell:X8} ({o.X:0.0}, {o.Y:0.0}, {o.Z:0.0})" : "none")}; " +
                 $"blueprints {Spot(site.Blueprints)}; Order Cache {Spot(site.OrderCache)}.");
    }

    private bool OnExcavation(HuntQuest quest) => _excavation?.Quest.Id == quest.Id;

    private static bool Holds(SavedCharacter character, uint entity) => character.Items.Any(i => i.Entity == entity && i.Equipped == 0);

    private static bool HoldsBlueprints(SavedCharacter character, HuntQuest quest) =>
        character.Items.Any(i => i.Quest == quest.Id && i.Entity == CragstoneBlueprints && i.Equipped == 0);

    /// <summary>What to do next on the excavation quest, for the journal, @quests and the Warder (null for any other quest).</summary>
    private string? ExcavationObjective(SavedCharacter character, HuntQuest quest)
    {
        if (!OnExcavation(quest)) return null;
        var stage = character.ActiveHunts.GetValueOrDefault(quest.Id)?.Stage ?? 0;
        if (HoldsBlueprints(character, quest)) return "the Cragstone Blueprints are found";
        if ((stage & StageLibrary) != 0) return "the Old Cragstone Library is open to you: find what the Drudges were after (its portal is in the western tunnel off the fountain room)";
        if (Holds(character, LibrarySeal)) return "the library's seal is whole: double-click it to open the way into the Old Cragstone Library";
        var held = SealFragments.Count(f => Holds(character, f));
        return held == 3 ? "all three seal fragments are found: fuse them (Craft tab, Quest Recipes: Fuse the Seal Fragments), or double-click one"
                         : $"{held}/3 seal fragments taken from the excavation's Drudges";
    }

    private string ObjectiveOf(SavedCharacter character, HuntQuest quest, uint done) => ExcavationObjective(character, quest) ?? Objective(quest, done);

    private void WarderSays(Connection client, string key)
    {
        if (_excavation?.Words.GetValueOrDefault(key) is { Length: > 0 } line)
            client.Send(Script2002.Chat($"{_excavation.Warder} says, \"{line}\"", 0x10));
    }

    /// <summary>The quest just given: the Warder's own words for it.</summary>
    private void ExcavationGiven(Connection client, HuntQuest quest)
    {
        if (OnExcavation(quest)) WarderSays(client, "offer");
    }

    /// <summary>The Warder asked about the quest under way: their own words for the step the character (or a fellow) has reached.</summary>
    private void ExcavationReport(Connection client, SavedCharacter character, HuntQuest quest)
    {
        if (!OnExcavation(quest) || !character.ActiveHunts.TryGetValue(quest.Id, out var hunt)) return;
        var fellowSeal = client.Fellowship?.Members.Any(m => m.Playing is { } fellow && fellow != character && Holds(fellow, LibrarySeal)) == true;
        WarderSays(client, (hunt.Stage & StageLibrary) != 0 ? "library" : Holds(character, LibrarySeal) || fellowSeal ? "seal"
            : SealFragments.Any(f => Holds(character, f)) ? "fragments" : "journey");
    }

    /// <summary>The Warder with nothing to give: while the quest waits to come round again, their own words for it. True when said.</summary>
    private bool ExcavationResting(Connection client, SavedCharacter character, WorldActor npc, DateTimeOffset now)
    {
        if (_excavation is not { } site || !site.Quest.From(npc) || character.ActiveHunts.ContainsKey(site.Quest.Id)) return false;
        if (!character.HuntCompletions.TryGetValue(site.Quest.Id, out var last) || now - last >= TimeSpan.FromSeconds(site.Quest.RepeatSeconds)) return false;
        WarderSays(client, "resting");
        return true;
    }

    /// <summary>
    /// A creature of the excavation fell (after its own loot is made): the seal's pieces on its corpse, and now and then an Emblem of Order
    /// (Drudge Raiders, Brave Crawlspace Vermin). The game's own loot gives the Drudge Raider the Small Seal Fragment (the captures saw it on
    /// 3 of 7 kills); a piece stays only for someone on the quest (the library not yet open to them) who has none of that kind, in the pack
    /// or on another of their corpses. A corpse of the quest's Drudges without a piece may hold one still missing. How many items the corpse
    /// gained (fewer than none when a piece was taken off it).
    /// </summary>
    private int DropExcavationLoot(Connection client, SavedCharacter owner, WorldActor creature)
    {
        if (_excavation is not { } site || _world is null || creature.SpawnAt.Cell >> 16 != ExcavationBlock) return 0;
        var templates = _world.Population.ItemTemplates;
        var changed = 0;
        var onQuest = owner.ActiveHunts.TryGetValue(site.Quest.Id, out var hunt) && (hunt.Stage & StageLibrary) == 0 &&
                      !Holds(owner, LibrarySeal) && !HoldsBlueprints(owner, site.Quest);
        var elsewhere = _corpseLoot.Where(p => p.Key != creature.Id && p.Value.Owner == owner.Id).SelectMany(p => p.Value.Items).Select(i => i.Entity).ToHashSet();
        var pieceHere = false;
        if (_corpseLoot.TryGetValue(creature.Id, out var own) && own.Owner == owner.Id)
        {
            foreach (var piece in own.Items.Where(i => SealFragments.Contains(i.Entity)).ToList())
                if (!onQuest || pieceHere || Holds(owner, piece.Entity) || elsewhere.Contains(piece.Entity)) { own.Items.Remove(piece); changed--; }
                else { pieceHere = true; client.Send(Script2002.Chat($"{site.Quest.Title}: {VaultGlyphs.WithArticle(piece.Name)} lies on its corpse.", 8)); }
            if (own.Items.Count == 0) _corpseLoot.Remove(creature.Id);
        }
        void Drop(uint entity)
        {
            var item = CorpseItem(templates[entity], 0);
            if (_corpseLoot.TryGetValue(creature.Id, out var existing) && existing.Owner == owner.Id) existing.Items.Add(item);
            else _corpseLoot[creature.Id] = new PendingCorpseLoot(owner.Id, [item]);
            changed++;
        }
        if (onQuest && !pieceHere && site.Drudges.Contains(creature.Id))
        {
            var wanted = SealFragments.Where(f => !Holds(owner, f) && !elsewhere.Contains(f)).ToArray();
            if (wanted.Length > 0 && Random.Shared.NextDouble() < FragmentChance)
            {
                var fragment = wanted[Random.Shared.Next(wanted.Length)];
                Drop(fragment);
                client.Send(Script2002.Chat($"{site.Quest.Title}: {VaultGlyphs.WithArticle(templates[fragment].Name)} lies on its corpse.", 8));
            }
        }
        if (creature.Entity is DrudgeRaider or BraveCrawlspaceVermin && Random.Shared.NextDouble() < EmblemChance) Drop(EmblemOfOrder);
        return changed;
    }

    /// <summary>Something taken into the pack: a seal fragment gives the quest recipe the first time and moves the journal on.</summary>
    private void ExcavationItemTaken(Connection client, SavedCharacter character, SavedItem item)
    {
        if (_excavation is not { } site || !SealFragments.Contains(item.Entity) || !character.ActiveHunts.TryGetValue(site.Quest.Id, out var hunt)) return;
        if ((hunt.Stage & StageRecipe) == 0)
        {
            hunt.Stage |= StageRecipe;
            character.KnownRecipes.Add(FuseSealRecipe);
            client.Send(Script2002.Chat(site.Words.GetValueOrDefault("recipe", "You have received the quest recipe that fuses the seal's fragments."), 8));
        }
        var held = SealFragments.Count(f => Holds(character, f));
        client.Send(Script2002.Chat(held == 3
            ? $"{site.Quest.Title}: all three seal fragments are yours. Fuse them in the Craft tab (Quest Recipes: Fuse the Seal Fragments), or double-click one of them."
            : $"{site.Quest.Title}: {held}/3 seal fragments.", 8));
        QuestEffect(client, character, QuestAdvanceEffect);
        UpdateJournal(client, site.Quest);
    }

    /// <summary>The seal's recipe made: the seal's own words and the journal's next step.</summary>
    private void ExcavationCrafted(Connection client, SavedCharacter crafter, CraftRecipe recipe)
    {
        if (_excavation is not { } site || recipe.Id != FuseSealRecipe) return;
        client.Send(Script2002.Chat(site.Words.GetValueOrDefault("fixed", "The seal is whole again."), 8));
        client.Send(Script2002.Chat("Double-click the Cragstone Library Seal to open the way into the Old Cragstone Library, for you and the fellows on the quest with you.", 8));
        if (crafter.ActiveHunts.ContainsKey(site.Quest.Id)) { QuestEffect(client, crafter, QuestAdvanceEffect); UpdateJournal(client, site.Quest); }
    }

    /// <summary>The seal's recipe may be made anywhere (the retail game's quest recipes needed no workbench).</summary>
    private static bool CraftedAnywhere(CraftRecipe recipe) => recipe.Id == FuseSealRecipe;

    /// <summary>Double-clicking (or using on something) one of the quest's things in the pack. True when it was one.</summary>
    private bool UseExcavationItem(Connection client, SavedCharacter character, SavedItem item)
    {
        if (_excavation is not { } site || _world is null) return false;
        if (SealFragments.Contains(item.Entity))
        {
            var held = SealFragments.Count(f => Holds(character, f));
            if (held < 3) { client.Send(Script2002.Chat($"One of the {3 - held} missing pieces of the seal, and the Drudges of the Old Cragstone Excavation carry the rest.", 8)); return true; }
            if (_world.Population.Crafting.Recipes.GetValueOrDefault(FuseSealRecipe) is { } recipe) Craft(client, recipe);
            return true;
        }
        if (item.Entity == LibrarySeal) { UseLibrarySeal(client, character, item); return true; }
        if (item.Entity == CragstoneBlueprints && item.Quest == site.Quest.Id)
        { client.Send(Script2002.Chat($"Take the {item.Name} to the {site.Warder}.", 8)); return true; }
        return false;
    }

    /// <summary>The seal used: the library opens for its user and the fellows on the quest, and the seal is spent.</summary>
    private void UseLibrarySeal(Connection client, SavedCharacter character, SavedItem seal)
    {
        var site = _excavation!;
        if (!character.ActiveHunts.TryGetValue(site.Quest.Id, out var hunt))
        { client.Send(Script2002.Chat($"The seal does nothing for you: the {site.Warder} gives the quest it belongs to.", 8)); return; }
        if ((hunt.Stage & StageLibrary) != 0)
        { client.Send(Script2002.Chat("The Old Cragstone Library is already open to you: keep the seal for a fellow on the quest, or let it be.", 8)); return; }
        RemoveUsedItem(client, character, seal);
        var opened = new List<string>();
        foreach (var member in client.Fellowship?.Members.ToArray() ?? [client])
        {
            if (member.Playing is not { } fellow || !fellow.ActiveHunts.TryGetValue(site.Quest.Id, out var theirs) || (theirs.Stage & StageLibrary) != 0 && fellow != character) continue;
            theirs.Stage |= StageLibrary;
            UpdateJournal(member, site.Quest);
            QuestEffect(member, fellow, QuestAdvanceEffect);
            if (fellow != character) { opened.Add(fellow.Name); member.Send(Script2002.Chat($"{character.Name} used the Cragstone Library Seal: the Old Cragstone Library's portal opens for you too.", 8)); }
        }
        hunt.Stage |= StageLibrary;
        _characters.Save();
        client.Send(Script2002.Chat($"The seal crumbles as its sigil wakes: the Old Cragstone Library's portal opens for you" +
                                    (opened.Count > 0 ? $" and for {string.Join(", ", opened)}." : ".") + " It stands in the western tunnel off the excavation's fountain room.", 8));
        Log.Info($"{character.Name} used the Cragstone Library Seal ({(opened.Count > 0 ? "with " + string.Join(", ", opened) : "alone")}).");
    }

    /// <summary>The library portal: true when the traveller may go through (the library is open to them, or they use their seal now).</summary>
    private bool PassLibraryPortal(Connection client, SavedCharacter character, WorldActor portal)
    {
        if (_excavation is not { LibraryPortal: { } library } site || library.Id != portal.Id) return true;
        var hunt = character.ActiveHunts.GetValueOrDefault(site.Quest.Id);
        if (hunt is not null && (hunt.Stage & StageLibrary) == 0 && character.Items.FirstOrDefault(i => i.Entity == LibrarySeal && i.Equipped == 0) is { } seal)
            UseLibrarySeal(client, character, seal);
        if (hunt is not null && (hunt.Stage & StageLibrary) != 0) return true;
        client.Send(Script2002.Chat(hunt is null
            ? $"The portal to the Old Cragstone Library is sealed. The {site.Warder} knows why the Drudges want in."
            : "The portal to the Old Cragstone Library is sealed. Fuse the three seal fragments the Drudges carry, then use the seal.", 8));
        return false;
    }

    /// <summary>A double-click on the blueprints in the library. False when the object is not them.</summary>
    private bool UseExcavationObject(Connection client, WorldActor actor)
    {
        if (_excavation is not { Blueprints: { } plans } site || plans.Id != actor.Id || client.Playing is not { } character) return false;
        if (character.Health == 0) { client.Send(Script2002.Chat("You must be alive to do that.")); return true; }
        if (WorldPopulation.Distance(Position(character), actor.At) > 4) { client.Send(Script2002.Chat("Move closer to take them.", 8)); return true; }
        if (client.WorldUseReadyAt > Elapsed) return true;
        client.WorldUseReadyAt = Elapsed + 1;
        var quest = site.Quest;
        if (!character.ActiveHunts.TryGetValue(quest.Id, out var hunt) || (hunt.Stage & StageLibrary) == 0)
        { client.Send(Script2002.Chat($"Old plans of Cragstone, crumbling with age. They are not yours to take: the {site.Warder} is the one to ask about them.", 8)); return true; }
        if (HoldsBlueprints(character, quest)) { client.Send(Script2002.Chat($"You have the {actor.Name}: take them to the {site.Warder}.", 8)); return true; }
        if (character.Items.Count(i => i.Equipped == 0) >= PackRoom) { client.Send(Script2002.Chat("Your backpack is full: make room to take them.")); return true; }
        var item = CopyOf(_world!.Population.ItemTemplates[CragstoneBlueprints], NextCharacterItemId(character));
        item.Quest = quest.Id;
        character.Items.Add(item);
        _characters.Save();
        client.Send(Script2002.Item(character, item));
        RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (build 239)
        UpdateJournal(client, quest);
        QuestEffect(client, character, QuestAdvanceEffect);
        client.Send(Script2002.Chat($"You take the {item.Name}. Return them to the {site.Warder}; fellows on the quest beside you share the credit.", 8));
        Log.Info($"{character.Name} took the {item.Name} in the Old Cragstone Library.");
        return true;
    }

    /// <summary>
    /// The Order Cache opens for an Emblem of Order, which it keeps (called by OpenChest when the cache is full). True when it may open:
    /// any other chest, or the emblem given; false (said so) without one.
    /// </summary>
    private bool UnlockOrderCache(Connection client, SavedCharacter character, WorldActor chest)
    {
        if (_excavation?.OrderCache?.Id != chest.Id) return true;
        if (character.Items.FirstOrDefault(i => i.Entity == EmblemOfOrder && i.Equipped == 0) is not { } emblem)
        {
            client.Send(Script2002.Chat($"The {chest.Name} is locked. An Emblem of Order opens it: Drudge Raiders and Brave Crawlspace Vermin carry them.", 8));
            return false;
        }
        RemoveUsedItem(client, character, emblem);
        client.Send(Script2002.Chat($"You press the {emblem.Name} into the lock, and the {chest.Name} opens.", 8));
        return true;
    }

    /// <summary>The blueprints handed in (from HandIn): the Warder's words, the blessing, and the seal's leftovers taken back.</summary>
    private void ExcavationHandedIn(Connection client, SavedCharacter character, HuntQuest quest)
    {
        if (!OnExcavation(quest)) return;
        WarderSays(client, "returned");
        WarderSays(client, "reward");
        var leftovers = character.Items.Where(i => i.Equipped == 0 && (SealFragments.Contains(i.Entity) || i.Entity == LibrarySeal)).ToList();
        foreach (var piece in leftovers) { character.Items.Remove(piece); client.Send(DestroyObject(piece.Id, piece.InstanceFor(character))); }
        if (leftovers.Count > 0) RefreshPack(client, character);
        client.HasteUntil = Elapsed + HasteMinutes * 60;
        client.Send(Script2002.Chat($"The {_excavation!.Warder}'s blessing quickens you: your skills recharge {(1 - HasteFactor) * 100:0}% sooner for {HasteMinutes:0} minutes.", 8));
        WarderSays(client, "next");
    }

    /// <summary>The blueprints handed in by one of a fellowship: the fellows on the quest near the Warder are done with them.</summary>
    private void ShareExcavationHandIn(Connection client, WorldActor npc, HuntQuest quest, DateTimeOffset now)
    {
        if (!OnExcavation(quest) || client.Fellowship is not { } group || client.Playing is not { } bringer) return;
        foreach (var member in group.Members.ToArray())
        {
            if (member == client || member.Playing is not { } fellow || !fellow.ActiveHunts.ContainsKey(quest.Id)) continue;
            if (WorldPopulation.Distance(Position(fellow), npc.At) is var metres && !(metres <= ShareMetres))
            { member.Send(Script2002.Chat($"{bringer.Name} brought the Cragstone Blueprints to the {npc.Name}; come within {ShareMetres:0} metres of them to share the credit next time.", 8)); continue; }
            member.Send(Script2002.Chat($"{bringer.Name} brought the Cragstone Blueprints to the {npc.Name}: you share the credit.", 8));
            HandIn(member, fellow, quest, now);
        }
    }

    /// <summary>
    /// Development aid (with --dev): <c>@excavation ready</c> counts the quest before it as done and lets the quest be taken again at once;
    /// <c>@excavation</c>, <c>@excavation portal</c>, <c>@excavation library</c>, <c>@excavation exit</c>, <c>@excavation cache</c> take you to the
    /// fountain room, the library portal, the blueprints, the far exit, the Order Cache.
    /// </summary>
    private bool HandleExcavationDevCommand(Connection client, SavedCharacter character, string[] words)
    {
        if (words.Length is 0 or > 2 || !words[0].Equals("@excavation", StringComparison.OrdinalIgnoreCase)) return false;
        if (_excavation is not { } site || _world is null) { client.Send(Script2002.Chat("The Old Cragstone Excavation is not in this world.")); return true; }
        var what = words.Length == 2 ? words[1].ToLowerInvariant() : "";
        if (what == "ready")
        {
            if (site.Quest.Prerequisite != 0) character.HuntCompletions[site.Quest.Prerequisite] = DateTimeOffset.UtcNow.AddDays(-1);
            character.HuntCompletions.Remove(site.Quest.Id);
            _characters.Save();
            client.Send(Script2002.Chat($"The quest before {site.Quest.Title} counts as done, and it can be taken now (development aid).", 8));
            return true;
        }
        var target = what switch
        {
            "" => ExcavationRooms.TryGetValue(0x103, out var f) ? new Placement((ExcavationBlock << 16) | 0x103, f.X, f.Y, f.Z, 0) : null,
            "portal" => site.LibraryPortal?.At, "library" => site.Blueprints?.SpawnAt, "exit" => site.FarExit?.At, "cache" => site.OrderCache?.At, _ => null
        };
        if (target is null) { client.Send(Script2002.Chat("Use @excavation, @excavation ready, portal, library, exit or cache.")); return true; }
        // Beside the thing, within reach of a double-click (4 metres); on it when no floor that near is found.
        var beside = what.Length == 0 ? target
            : _world.Population.Surfaces.NearestGround(target with { X = target.X - 1.5f, Heading = 64 }) is { } near && near.Cell == target.Cell &&
              WorldPopulation.Distance(near, target) < 3 ? near : target;
        Relocate(client, beside);
        client.Send(Script2002.Chat($"You travel to the Old Cragstone Excavation{(what.Length > 0 ? $" ({what})" : "")} (development aid).", 8));
        return true;
    }

    /// <summary>How much of a skill's recharge time is left to run: less under the Warder's blessing.</summary>
    private float RechargeFactor(SavedCharacter character) =>
        _clients.Values.FirstOrDefault(c => c.Playing == character) is { } client && client.HasteUntil > Elapsed ? HasteFactor : 1;

    /// <summary>Text from the installed game's string tables (local_English.dat), its small grammar tags left out.</summary>
    private sealed class DataText(DatReader language)
    {
        private readonly Dictionary<uint, StringTable?> _tables = new();

        private string Lookup(uint tableId, StringId id, int depth)
        {
            if (!_tables.TryGetValue(tableId, out var table))
            {
                table = null;
                var did = new DataId(tableId);
                if (language.contains(did))
                    try { using var reader = new AC2Reader(new MemoryStream(language.readFileBytes(did))); table = new StringTable(reader); }
                    catch (Exception) { /* a layout this reader does not know */ }
                _tables[tableId] = table;
            }
            var entry = table?.strings.GetValueOrDefault(id);
            if (entry is null) return "";
            if (entry.strings?.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) is { } text) return Clean(text);
            return depth < 3 && entry.table != 0 && entry.table != tableId ? Lookup(entry.table, id, depth + 1) : "";
        }

        private static string Clean(string text) => Regex.Replace(text, @"\s*\[[A-Za-z]{1,4}\]", "").Trim();

        public string Name(StringInfo? info) => info is null ? "" : info.literalValue is { } literal ? Clean(literal) : Lookup(info.tableDid.id, info.stringId, 0);

        public Dictionary<string, string> Lines(params (string Key, uint Table, uint Id)[] wanted)
        {
            var lines = new Dictionary<string, string>();
            foreach (var (key, table, id) in wanted)
                if (Lookup(table, new StringId(id), 0) is { Length: > 0 } text) lines[key] = text;
            return lines;
        }
    }
}
