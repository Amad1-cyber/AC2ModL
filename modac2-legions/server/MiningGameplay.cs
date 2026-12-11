// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Mining stones (0.4.75, your "create stones every place after place for mining, "mining stones" pick-axes crack them open for
/// minerals to craft"), made of the 2002 game's own mining set: its mines (Ore Mine, Stone Quarry, Crystal Mine, Celestial Matter Mine,
/// Dark Metal Mine, Energy Lattice Mine: usable objects, weenie type 0xD0081) and its gathering tools (Lesser, plain and Greater
/// Pickaxes, Chisels and Mattocks, held in the main hand), with its own gathering motions (Craft_Pickaxe 0x4100014D, Craft_Chisel
/// 0x41000149, Craft_Mattock 0x4100014C, in every player body's motion table).
/// <list type="bullet">
/// <item>Where: every mine the captures saw that the 2002 world has (WorldPopulation: 402 rows, most of them Celestial Matter, Crystal and
/// Energy Lattice Mines, some in dungeons), and Kingsland's own Ore Mines and Stone Quarries beside every second wilderness camp.</item>
/// <item>How: hold a pickaxe, chisel or mattock and double-click a stone within <see cref="MineReach"/>: the swing lasts
/// <see cref="SwingSeconds"/>, then the stone gives its mineral, 1 to 3 units by the tool's grade, one more with the stone's own tool
/// (a pickaxe for ore and dark metal, a chisel for crystal and celestial matter, a mattock for stone and energy lattice), and now and
/// then its rarer one (Silver, Obsidian, Gemstone or a mote). The data names no yields: these are Kingsland's.</item>
/// <item>Running out: a stone gives <see cref="MineCharges"/> times, then is cracked open and worked out for
/// <see cref="MineRegrowSeconds"/> while it grows back.</item>
/// <item>Tools: every trader sells them (content/npc-life.json "tools"), 10, 30 and 90 gold by grade.</item>
/// </list>
/// The minerals are the crafting materials the recipes use (@materials, @recipes).
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>A kind of mining stone: its mineral and rarer find (crafting material keys), the tool that suits it best, and how
    /// often it gives the rarer one.</summary>
    internal sealed record MineKind(string Name, uint Mineral, uint Rare, string BestTool, int RarePercent);

    internal static readonly Dictionary<uint, MineKind> MineKinds = new()
    {
        [0x47000835] = new("Ore Mine", 0x10030000, 0x10030001, "Pickaxe", 12),               // Iron; Silver
        [0x47000856] = new("Stone Quarry", 0x10040000, 0x10040001, "Mattock", 12),           // Stone; Obsidian
        [0x4700084E] = new("Crystal Mine", 0x10020000, 0x10020001, "Chisel", 12),            // Crystal; Gemstone
        [0x47000846] = new("Celestial Matter Mine", 0x50010000, 0x50080000, "Chisel", 8),    // Celestial Matter; Relic Mote
        [0x47000852] = new("Dark Metal Mine", 0x50020000, 0x50040000, "Pickaxe", 8),         // Dark Metal; Chorizite Mote
        [0x4700085D] = new("Energy Lattice Mine", 0x50030000, 0x50070000, "Mattock", 8),     // Energy Lattice; Pyreal Mote
    };

    /// <summary>The 2002 game's gathering tools: their kind and grade (1 Lesser, 2 plain, 3 Greater).</summary>
    internal static readonly Dictionary<uint, (string Kind, int Grade)> MiningTools = new()
    {
        [0x47001125] = ("Pickaxe", 1), [0x47001129] = ("Pickaxe", 2), [0x4700111C] = ("Pickaxe", 3),
        [0x4700111F] = ("Chisel", 1), [0x47001113] = ("Chisel", 2), [0x47001116] = ("Chisel", 3),
        [0x47001124] = ("Mattock", 1), [0x47001128] = ("Mattock", 2), [0x4700111B] = ("Mattock", 3),
    };

    /// <summary>A tool's swing: the game's own gathering motion for it.</summary>
    private static uint MiningMotion(string tool) => tool switch { "Chisel" => 0x41000149u, "Mattock" => 0x4100014Cu, _ => 0x4100014Du };

    private const float MineReach = 6, SwingSeconds = 3, MineRegrowSeconds = 600;
    private const int MineCharges = 4;
    /// <summary>Kingsland's own stones: one beside every second wilderness camp (an Ore Mine and a Stone Quarry in turn), this far from it.</summary>
    private const float CampStoneDistance = 18;
    private const ulong FirstCampStone = 0x8140F60000000000UL;

    /// <summary>Each stone's uses left and, once worked out, when it has grown back.</summary>
    private readonly Dictionary<ulong, (int Charges, float RegrowAt)> _mines = new();
    private readonly Dictionary<ulong, MineKind> _craftGatheringSites = new();

    private MineKind? MineKindOf(WorldActor actor) => _craftGatheringSites.GetValueOrDefault(actor.Id) ?? MineKinds.GetValueOrDefault(actor.Entity);

    private void PlaceCraftGatheringSites()
    {
        if (_world is null || _hall.Count == 0) return;
        var population = _world.Population;
        var anchor = population.Actors[_hall[0]].At;
        var kinds = new[]
        {
            new MineKind("Acid Spring", 0x10010000, 0x10010001, "Chisel", 12),
            new MineKind("Lumber Camp", 0x10050000, 0x10050001, "Hatchet", 12),
        };
        for (var i = 0; i < kinds.Length; i++)
        {
            var kind = kinds[i];
            var sites = Enumerable.Range(0, 16).Select(direction =>
            {
                var angle = (direction + i * 8) * MathF.Tau / 16;
                var (cell, x, y) = OutdoorGrid.Offset(anchor.Cell, anchor.X, anchor.Y, 12 * MathF.Cos(angle), 12 * MathF.Sin(angle));
                return population.Surfaces.OpenLand(cell, x, y);
            }).OfType<Placement>().Where(at => _craftGatheringSites.Keys.All(id =>
                WorldPopulation.Distance(at, population.Actors[id].At) > MineReach)).ToList();
            // The first open spot for the spring was under Arwic's Shelter Guard. Keep the node even if a custom hall is crowded.
            var site = sites.FirstOrDefault(at => !population.Near(at, MineReach).Any(a => a.IsNpc)) ?? sites.FirstOrDefault();
            if (site is null) continue;
            var actor = new WorldActor
            {
                Id = FirstCampStone + 0x10000 + (uint)i, Entity = ForgeEntity,
                Visual = population.MineLooks.GetValueOrDefault(i == 0 ? 0x4700084Eu : 0x47000856u),
                Type = 0xD0081, Name = kind.Name, At = site, SpawnAt = site, Scale = 1, Orientation = [1, 0, 0, 0],
                Description = $"A resource site for {MaterialName(kind.Mineral)}. Equip a gathering tool to harvest it.",
            };
            if (actor.Visual == 0) continue;
            population.Add(actor);
            population.Mines.Add(actor.Id);
            _craftGatheringSites.Add(actor.Id, kind);
        }
    }

    private (string Kind, int Grade)? GatherTool(SavedItem item)
    {
        if (MiningTools.TryGetValue(item.Entity, out var tool)) return tool;
        if (Hatchets.TryGetValue(item.Entity, out var grade)) return ("Hatchet", grade);
        if (_world?.Population.Crafting.Recipes.Values.FirstOrDefault(r =>
            r.Class.StartsWith("Rcp_Tool", StringComparison.Ordinal) && r.Class.Contains("Hatchet", StringComparison.Ordinal) &&
            r.Products.Any(p => p.Entity == item.Entity)) is not { } hatchet) return null;
        return ("Hatchet", hatchet.Class.Contains("Greater", StringComparison.Ordinal) ? 3 :
            hatchet.Class.Contains("Lesser", StringComparison.Ordinal) ? 1 : 2);
    }

    /// <summary>At start-up: Kingsland's own stones beside the wilderness camps (the captured ones came with the world).</summary>
    private int PlaceMiningStones()
    {
        if (_world is null) return 0;
        var population = _world.Population;
        var placed = 0; var index = 0;
        foreach (var camp in population.CampSpots)
        {
            if (index++ % 2 != 0) continue;
            var entity = placed % 2 == 0 ? 0x47000835u : 0x47000856u;
            if (!population.ItemTemplates.ContainsKey(entity) && population.MineLooks.GetValueOrDefault(entity) == 0) continue;
            // Beside the camp, on open land, turned at random.
            Placement? spot = null;
            for (var tries = 0; tries < 8 && spot is null; tries++)
            {
                var angle = (index * 1.7f + tries * 0.8f) % (2 * MathF.PI);
                var (cell, x, y) = OutdoorGrid.Offset(camp.Cell, camp.X, camp.Y, MathF.Cos(angle) * CampStoneDistance, MathF.Sin(angle) * CampStoneDistance);
                spot = population.Surfaces.OpenLand(cell, x, y);
            }
            var visual = population.MineLooks.GetValueOrDefault(entity);
            if (spot is null || visual == 0) continue;
            var id = FirstCampStone | (uint)placed;
            var heading = (byte)(placed * 37);
            var half = heading * MathF.PI / 255;
            var stone = new WorldActor
            {
                Id = id, Entity = entity, Visual = visual, Type = 0xD0081, Name = MineKinds[entity].Name,
                At = spot with { Heading = heading }, SpawnAt = spot with { Heading = heading }, Scale = 1,
                Orientation = [MathF.Cos(half), 0, 0, -MathF.Sin(half)],
                Description = "A mining stone: hold a pickaxe, chisel or mattock and double-click it for its minerals.",
            };
            if (population.Actors.ContainsKey(id)) continue;
            population.Add(stone); population.Mines.Add(id); placed++;
        }
        var kinds = population.Mines.Select(m => population.Actors.GetValueOrDefault(m)).Where(a => a is not null)
            .GroupBy(a => a!.Name).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}");
        Log.Info($"Mining stones: {population.Mines.Count} in all ({string.Join(", ", kinds)}); {placed} of them Kingsland's own beside wilderness camps. " +
                 $"Hold a pickaxe, chisel or mattock and double-click one.");
        return placed;
    }

    /// <summary>A double-click on a mining stone: the swing begins, or why it cannot. False when the object is not a stone.</summary>
    private bool UseMine(Connection client, WorldActor stone)
    {
        if (MineKindOf(stone) is not { } kind || client.Playing is not { } who) return false;
        var held = who.Items.FirstOrDefault(i => i.Equipped == 0x40);
        if (held is null || GatherTool(held) is not { } tool)
        { client.Send(Script2002.Chat($"{kind.Name}: hold a gathering tool and double-click to gather {MaterialName(kind.Mineral)}. A {kind.BestTool} works best.", 8)); return true; }
        if (WorldPopulation.Distance(Position(who), stone.At) > MineReach)
        { client.Send(Script2002.Chat($"Move closer to the {kind.Name} to mine it.", 8)); return true; }
        if (client.Attacking || InCombat(client, who)) { client.Send(Script2002.Chat("Leave the fight before you mine.")); return true; }
        if (client.MiningStone != 0 || client.ChopDoneAt > 0)
        { client.Send(Script2002.Chat("You are already at work.")); return true; }
        var state = _mines.GetValueOrDefault(stone.Id, (Charges: MineCharges, RegrowAt: 0f));
        if (state.Charges <= 0 && Elapsed < state.RegrowAt)
        { client.Send(Script2002.Chat($"This {kind.Name} is cracked open and worked out; it grows back in {Math.Ceiling((state.RegrowAt - Elapsed) / 60):0} minute(s).", 8)); return true; }
        client.MiningStone = stone.Id; client.MiningDoneAt = Elapsed + SwingSeconds;
        var visual = Appearance.Find(who.Species, who.Sex)?.Visual ?? 0;
        var motion = tool.Kind == "Hatchet" ? ChopMotion : MiningMotion(tool.Kind);
        if (_world?.Population.Animations.Supports(visual, client.CombatMode, motion) == true)
            BroadcastPlayer(client, Behavior(who.Id, who.Instance, ++client.BehaviorStamp, motion));
        client.Send(Script2002.Chat($"You swing your {held.Name} at the {kind.Name}...", 8));
        return true;
    }

    /// <summary>Each tick: a finished swing's minerals.</summary>
    private void TickMining()
    {
        foreach (var client in _clients.Values.Where(c => c.MiningStone != 0 && Elapsed >= c.MiningDoneAt).ToList())
        {
            var stoneId = client.MiningStone; client.MiningStone = 0;
            if (client.Playing is not { Health: > 0 } who || _world?.Population.Actors.GetValueOrDefault(stoneId) is not { } stone ||
                MineKindOf(stone) is not { } kind) continue;
            if (who.Items.FirstOrDefault(i => i.Equipped == 0x40) is not { } held || GatherTool(held) is not { } tool ||
                WorldPopulation.Distance(Position(who), stone.At) > MineReach + 2 || client.Attacking || InCombat(client, who))
            { client.Send(Script2002.Chat("You stopped mining.", 8)); continue; }
            var state = _mines.GetValueOrDefault(stone.Id, (Charges: MineCharges, RegrowAt: 0f));
            if (state.Charges <= 0 && Elapsed < state.RegrowAt)
            { client.Send(Script2002.Chat($"The {kind.Name} was worked out before you finished.", 8)); continue; }
            var units = (uint)(tool.Grade + (tool.Kind == kind.BestTool ? 1 : 0) + Random.Shared.Next(2));
            var rare = Random.Shared.Next(100) < kind.RarePercent + tool.Grade * 2;
            var vocation = kind.BestTool == "Hatchet" ? "Woodcutting" : "Mining";
            var quality = RollGatheredQuality(who, vocation, tool.Grade);
            var found = new List<string>();
            if (AddMaterial(client, who, kind.Mineral, units, quality) is { } mineral) found.Add($"{units} {mineral}");
            if (rare && AddMaterial(client, who, kind.Rare, 1, quality) is { } extra) found.Add($"1 {extra}");
            if (found.Count == 0)
            { client.Send(Script2002.Chat("Your backpack is full: the minerals fall back into the stone.", 8)); continue; }
            var lesson = TeachVocation(who, vocation, 10);
            if (TeachGatheringSkill(client, who, MiningSkillOf(kind)) is { } craftLesson) lesson = lesson is null ? craftLesson : $"{lesson} {craftLesson}";
            state.Charges = (state.Charges <= 0 ? MineCharges : state.Charges) - 1;
            if (state.Charges <= 0) state.RegrowAt = Elapsed + MineRegrowSeconds;
            _mines[stone.Id] = state;
            _characters.Save();
            client.Send(Script2002.Chat($"You crack the {kind.Name} open: {string.Join(" and ", found)}{(rare ? " (a rare find!)" : "")}." +
                  (state.Charges <= 0 ? $" The stone is worked out; it grows back in {MineRegrowSeconds / 60:0} minutes." : "") +
                  (lesson is null ? "" : $" {lesson}"), 8));
            Log.Info($"{who.Name} mined {kind.Name} 0x{stone.Id:X16}: {string.Join(", ", found)}.");
        }
    }

    private string MaterialName(uint key) => _world?.Population.Crafting.Materials.GetValueOrDefault(key)?.Name ?? "minerals";

    internal static SavedItem? MaterialStack(IEnumerable<SavedItem> bag, SavedItem template, uint amount, ulong excluded = 0, uint quality = 0) =>
        bag.FirstOrDefault(item => item.Id != excluded && item.Equipped == 0 && item.Entity == template.Entity &&
            item.Quest == 0 && !item.Bonded && item.CraftedRecipe == 0 && item.MaterialQuality == quality && item.MaterialPurity == 0 &&
            !IsManual(item) && (ulong)item.Quantity + amount <= CraftCatalog.MaximumStack);

    /// <summary>Units of a crafting material into the pack, on a stack of it if one has room (as @material puts them); its name, or
    /// null when the pack is full.</summary>
    private string? AddMaterial(Connection client, SavedCharacter character, uint key, uint amount, uint quality = 0)
    {
        if (_world?.Population.Crafting.Materials.GetValueOrDefault(key) is not { } template || amount == 0) return null;
        var stack = MaterialStack(character.Items, template, amount, quality: quality);
        if (stack is null && character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) return null;
        var existing = stack is not null;
        stack ??= CraftCopy(character, template);
        if (!existing)
        {
            stack.Quantity = 0;
            stack.MaterialQuality = quality;
            stack.Name = GatheredMaterialName(template.Name, quality);
            if (quality != 0) stack.NativeName = null;
            character.Items.Add(stack);
        }
        stack.Quantity += amount;
        RefreshCraftItem(client, stack, existing);
        RefreshPack(client, character);
        return stack.Name;
    }

    /// <summary>@mine [name] (a development world's command): to the nearest matching resource site.</summary>
    private bool HandleMineCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (!DevFor(client) || client.Playing is not { } who || _world is null ||
            !(command.Equals("@mine", StringComparison.OrdinalIgnoreCase) || command.StartsWith("@mine ", StringComparison.OrdinalIgnoreCase))) return false;
        var filter = command[5..].Trim();
        var here = Position(who);
        var nearest = _world.Population.Mines.Select(id => _world.Population.Actors.GetValueOrDefault(id)).OfType<WorldActor>()
            .Where(a => a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).MinBy(a => WorldPopulation.Distance(here, a.At));
        if (nearest is null)
        {
            client.Send(Script2002.Chat(filter.Length == 0 ? "This world has no mining stones." : $"No resource site matches '{filter}'."));
            return true;
        }
        var (cell, x, y) = OutdoorGrid.IsOutdoor(nearest.At.Cell) ? OutdoorGrid.Offset(nearest.At.Cell, nearest.At.X, nearest.At.Y, 3, 0) : (nearest.At.Cell, nearest.At.X, nearest.At.Y);
        Relocate(client, nearest.At with { Cell = cell, X = x, Y = y });
        client.Send(Script2002.Chat($"You travel to a {nearest.Name} (development aid; object 0x{nearest.Id:X16}).", 8));
        return true;
    }
}
