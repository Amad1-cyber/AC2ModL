// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Crafting vocations, failure rolls, random mutations, communal forges and enchantment extraction (0.4.75, your "create add update" of
/// "Crafting vocations, native recipe windows, retail failure rolls and random stat mutations", "Enchantment extraction and compatible
/// input/output records" and "Communal forge/workshop interactions and bonuses"). The 2002 data names the vocations (Voc_HumanArmorcrafting
/// and the like), forges (its Test Forges) and trait extraction (TraitExtractionTemplate) but not the server's numbers, so these are
/// Kingsland's, kept simple:
/// <list type="bullet">
/// <item>Vocations: Weaponcraft, Armorcraft, Tailoring, Jewelcraft, Alchemy and Toolmaking, by what a recipe makes, plus
/// Mining, Butchery and Woodcutting.
/// Each craft gives its vocation experience (the recipe's level + 10; half on a failure), and a successful gathering action gives 10;
/// level n needs 10·n·(n+1). <c>@vocations</c> shows the separate, automatically applied craft experience.</item>
/// <item>Failure: a craft fails <see cref="FailurePercent"/> of the time: 25% at a vocation level equal to half the recipe's, 3 points
/// less for each level above that (never under 2%, never over 40%), halved at a forge. A failure spends half of each material, makes
/// nothing, and still teaches a little.</item>
/// <item>Mutations: a craft that succeeds comes out better now and then (10% + the vocation's lead, at most 35%; 5 points more at a forge,
/// 5 more when another crafter has worked that forge in the last 5 minutes): one or two quality more (at most 3, as quality always was:
/// more weapon damage or armour), named for it ("Keen", "Sturdy", "Fine", "Potent"; "Masterwork" for two).</item>
/// <item>Communal forges: the game's own forge stands beside every town vendor who sells (<see cref="PlaceForges"/>). It is a workbench
/// of its own (no vendor's needed), halves the failure chance, and raises the mutation chance; crafters who share a forge within 5
/// minutes get the communal bonus (and a quarter more vocation experience).</item>
/// <item>Enchantment: <c>@extract N</c> breaks item N of the pack (@items) that has quality or a treasure grade into motes (a Pyreal Mote
/// for each point, and a Relic Mote from treasure or a Chorizite Mote from a craft); <c>@imbue N</c>, at a forge, spends 1 Pyreal Mote
/// and 1 Relic or Chorizite Mote to raise a weapon, armour or jewel's quality by one (at most 3).</item>
/// </list>
/// </summary>
internal sealed partial class GameServer
{
    internal static readonly string[] Vocations = ["Weaponcraft", "Armorcraft", "Tailoring", "Jewelcraft", "Alchemy", "Toolmaking", "Mining", "Butchery", "Woodcutting"];

    /// <summary>The replays' servers (MODAC2_STEADY_CRAFT=1, set by tests/Run-ProtocolReplay.ps1) roll no failures or mutations, so a
    /// recipe always makes exactly what it names; the rolls' chances are checked on their own.</summary>
    internal static bool SteadyCrafting { get; } = Environment.GetEnvironmentVariable("MODAC2_STEADY_CRAFT") == "1";
    private const float ForgeReach = 10, CommunalSeconds = 300;
    /// <summary>
    /// A forge's entity is the Ore Mine's (0x47000835): its script class, Mine_Iron, is finished, so the game can run it. The 2002 data's
    /// own "Test Forge" (entity 0x4700132C) names script class 0xDB, which the game's script library does not have, and a game with one
    /// in view crashed in its script function lookup (ac2client.exe+0x3F72D / +0x3F74B) a few seconds after drawing a town: found on
    /// 1 December 2026 by leaving each new kind of object out of the world in turn (MODAC2_DIAG_OMIT) and watching the real game; only
    /// the forges mattered. The forge is still drawn as the Test Forge's model (<see cref="ForgeLook"/>), and a double-click reaches it
    /// before the mining code does (TravelGameplay.UseWorldObject).
    /// </summary>
    private const uint ForgeEntity = 0x47000835, ForgeLook = 0x1F00031B;
    /// <summary>
    /// 0.4.91: a forge that holds the crafting bench's window (CraftBenchWindow.cs) is a container to the game, as a treasure chest is: the game
    /// opened no loot window on the forge as an Ore Mine (checked in the real game, <c>--only craftbench</c>: the server's window went unseen), so
    /// the forges now carry the tier 1 chest's entity and type (a finished script class too: the game runs it) and are still drawn as the forge's model.
    /// </summary>
    private const uint ForgeContainerEntity = 0x47001399;
    private const ulong FirstForge = 0x8140F80000000000UL;
    private const uint PyrealMote = 0x50070000, ChorizitedMote = 0x50040000, RelicMote = 0x50080000;

    /// <summary>Each forge's recent crafters: when each last crafted there (the communal bonus).</summary>
    private readonly Dictionary<ulong, Dictionary<ulong, float>> _forgeUse = new();
    private readonly HashSet<ulong> _forges = new();

    /// <summary>The vocation a recipe belongs to, by what it makes.</summary>
    internal static string VocationOf(CraftRecipe recipe, SavedItem? product)
    {
        if (recipe.CraftVocation is { } vocation) return vocation;
        if (recipe.Class.StartsWith("Rcp_HumanVial", StringComparison.Ordinal)) return "Alchemy";
        // The tools (Rcp_ToolHatchet, Rcp_ToolGreaterPickaxe, ... restored on 1 December 2026): the 2002 forges' fourth craft.
        if (recipe.Class.StartsWith("Rcp_Tool", StringComparison.Ordinal)) return "Toolmaking";
        if (product is null) return "Alchemy";
        if ((product.Mask & Apparel.HandSlots) != 0) return "Weaponcraft";
        if ((product.Mask & Apparel.BodySlots) != 0)
            return recipe.Name.Contains("Cloth", StringComparison.OrdinalIgnoreCase) || recipe.Name.Contains("Robe", StringComparison.OrdinalIgnoreCase) ? "Tailoring" : "Armorcraft";
        if ((product.Mask & Apparel.AllSlots) != 0) return "Jewelcraft";
        return "Alchemy";
    }

    /// <summary>A vocation's level from its experience: level n needs 10·n·(n+1) (20 for 1, 1100 for 10, 25500 for 50).</summary>
    internal static uint VocationLevel(uint experience)
    {
        var level = 0u;
        while (level < 100 && 10u * (level + 1) * (level + 2) <= experience) level++;
        return level;
    }

    /// <summary>The chance (percent) that a craft fails, by the vocation's level against the recipe's.</summary>
    internal static int FailurePercent(uint vocationLevel, uint recipeLevel, bool atForge)
    {
        var lead = (int)vocationLevel - (int)recipeLevel / 2;
        var chance = Math.Clamp(25 - 3 * lead, 2, 40);
        return atForge ? Math.Max(1, chance / 2) : chance;
    }

    /// <summary>The chance (percent) that a successful craft is better than its recipe.</summary>
    internal static int MutationPercent(uint vocationLevel, uint recipeLevel, bool atForge, bool communal) =>
        Math.Clamp(10 + Math.Max(0, (int)vocationLevel - (int)recipeLevel / 2), 10, 35) + (atForge ? 5 : 0) + (communal ? 5 : 0);

    /// <summary>Grade and experience improve the chance of gathering a higher-rated material in Kingsland.</summary>
    internal static uint GatheredQuality(int toolGrade, uint vocationLevel, int roll)
    {
        var chance = 10 + 3 * (toolGrade - 1) + (int)Math.Min(20u, vocationLevel);
        if (roll >= chance) return 0;
        if (toolGrade == 3 && roll == 0) return 3;
        return roll < chance / 4 ? 2u : 1u;
    }

    private static uint RollGatheredQuality(SavedCharacter who, string vocation, int toolGrade) =>
        SteadyCrafting ? 0 : GatheredQuality(toolGrade, VocationLevel(who.VocationXp.GetValueOrDefault(vocation)), Random.Shared.Next(100));

    private static string GatheredMaterialName(string name, uint quality) => quality switch
    {
        1 => $"Fine {name}", 2 => $"Choice {name}", 3 => $"Exceptional {name}", _ => name
    };

    /// <summary>The forge within reach, if any.</summary>
    private WorldActor? NearForge(SavedCharacter who)
    {
        if (_world is null) return null;
        var here = Position(who);
        return _forges.Select(id => _world.Population.Actors.GetValueOrDefault(id)).Where(f => f is not null && WorldPopulation.Distance(here, f.At) <= ForgeReach)
            .MinBy(f => WorldPopulation.Distance(here, f!.At));
    }

    /// <summary>
    /// The ground the forge's model covers round where it stands, in metres east (x) and north (y), with a metre and a half to spare:
    /// the Test Forge (setup 0x040002F2) is 9 m by 15 m and its first placement frame shifts it 0.65 m east and 2.6 m north, so both
    /// ways of drawing it are covered. The game gives its base no collision: whoever stands on it is drawn sunk into it.
    /// </summary>
    private const float ForgeWest = 6f, ForgeEast = 6.6f, ForgeSouth = 8.8f, ForgeNorth = 11.4f;

    /// <summary>Where a forge may stand from its vendor, nearest first: beyond the base's edge on each side, and within
    /// <see cref="ForgeReach"/> where the base allows (so a crafter at the vendor can use it).</summary>
    private static readonly (float DX, float DY)[] ForgeOffsets = [(6.5f, 0), (-7f, 0), (6.5f, 3), (6.5f, -3), (-7f, 3), (-7f, -3), (0, 9), (0, -11.5f)];

    /// <summary>Whether a forge standing at <paramref name="forge"/> would cover <paramref name="place"/> (outdoors, the forge unturned).</summary>
    private static bool UnderForge(Placement forge, Placement place)
    {
        if (!OutdoorGrid.IsOutdoor(forge.Cell) || !OutdoorGrid.IsOutdoor(place.Cell)) return false;
        var dx = place.X - forge.X + ((int)(place.Cell >> 24) - (int)(forge.Cell >> 24)) * OutdoorGrid.Block;
        var dy = place.Y - forge.Y + ((int)((place.Cell >> 16) & 255) - (int)((forge.Cell >> 16) & 255)) * OutdoorGrid.Block;
        return dx > -ForgeWest && dx < ForgeEast && dy > -ForgeSouth && dy < ForgeNorth;
    }

    /// <summary>At start-up: a communal forge beside every town vendor who sells (the game's own forge model).</summary>
    private int PlaceForges()
    {
        if (_world is null) return 0;
        var population = _world.Population;
        var visual = ForgeLook;
        var placed = 0; var crowded = 0;
        var keepClear = population.Actors.Values.Where(a => a.IsNpc || a.IsPortal).ToList();
        foreach (var vendor in population.Actors.Values.Where(a => a.IsNpc && a.StoreOffers.Count > 0 && OutdoorGrid.IsOutdoor(a.At.Cell)).OrderBy(a => a.Id).ToList())
        {
            if (!StartArea.CommunalForges && StartArea.Near(vendor.At)) continue; // the start area is left clear of forges (StartArea.cs)
            // Where its base clears every person and portal (build 237: 4 m east and 2 m north of the vendor, the base covered the
            // vendor, who stood in it to the hips: your "Human Weapon Vendor drawn sunk", Arwic, 10 December).
            Placement? spot = null;
            foreach (var (dx, dy) in ForgeOffsets)
            {
                var (cell, x, y) = OutdoorGrid.Offset(vendor.At.Cell, vendor.At.X, vendor.At.Y, dx, dy);
                var at = population.Surfaces.OpenLand(cell, x, y) ?? population.Surfaces.Ground(new Placement(cell, x, y, vendor.At.Z, 0));
                if (at is null || MathF.Abs(at.Z - vendor.At.Z) > 3 || keepClear.Any(a => UnderForge(at, a.At))) continue;
                spot = at; break;
            }
            if (spot is null) { crowded++; continue; }
            var id = FirstForge | (uint)placed;
            if (population.Actors.ContainsKey(id)) continue;
            var forge = new WorldActor
            {
                Id = id, Entity = ForgeContainerEntity, Visual = visual, Type = ChestType, Name = "Communal Forge",
                At = spot with { Heading = vendor.At.Heading }, SpawnAt = spot with { Heading = vendor.At.Heading }, Scale = 1,
                Orientation = [1, 0, 0, 0],
                Description = "A forge any crafter may use: crafting here fails half as often, comes out better more often, and crafters who share it help each other.",
            };
            population.Add(forge); _forges.Add(id); placed++;
        }
        Log.Info($"Communal forges: {placed}, beside every town vendor who sells, each where its base clears every person and portal" +
                 $"{(crowded > 0 ? $" ({crowded} vendor(s) have no clear ground near them and no forge)" : "")}.");
        return placed;
    }

    /// <summary>A double-click on a forge: what it offers. False when the object is not one.</summary>
    private bool UseForge(Connection client, WorldActor forge)
    {
        if (!_forges.Contains(forge.Id) || client.Playing is not { } who) return false;
        var mates = _forgeUse.GetValueOrDefault(forge.Id)?.Count(p => p.Key != who.Id && Elapsed - p.Value <= CommunalSeconds) ?? 0;
        if (_hall.Contains(forge.Id))
        {
            client.Send(Script2002.Chat($"{forge.Name}: the Crafting Hall of Arwic. Every recipe is open here (@recipes WORD lists them: swords, shields, Copper, Steel, Gold, Toolmaking, Alchemy...), " +
                $"@materials and @material NAME COUNT sell every material, @craft ID makes it, and the forge halves the failures. {(mates > 0 ? $"{mates} other crafter(s) worked it lately: the communal bonus is on." : "Craft beside others for the communal bonus.")}", 8));
        }
        else
            client.Send(Script2002.Chat($"A Communal Forge: craft here (@craft ID) without a vendor, with half the chance to fail and more to make something better; " +
                $"@imbue N raises a thing's quality with motes. {(mates > 0 ? $"{mates} other crafter(s) worked it lately: the communal bonus is on." : "Craft beside others for the communal bonus.")}", 8));
        // The crafting bench in the loot window (CraftBenchWindow.cs, 0.4.91), when the crafter is alive, out of combat and within reach.
        if (who.Health > 0 && WorldPopulation.Distance(Position(who), forge.At) <= ForgeReach && !client.Attacking &&
            !(_world?.Population.Actors.Values.Any(a => a.IsCreature && a.Health > 0 && a.Attacker == who.Id) ?? false))
            OpenCraftBench(client, forge);
        else client.Send(Script2002.Chat("Stand at the forge, out of combat, to open its crafting bench.", 8));
        return true;
    }

    /// <summary>Records a craft at a forge, and whether another crafter used it lately (the communal bonus).</summary>
    private bool CraftedAtForge(WorldActor forge, SavedCharacter who)
    {
        if (!_forgeUse.TryGetValue(forge.Id, out var users)) _forgeUse[forge.Id] = users = new();
        foreach (var stale in users.Where(p => Elapsed - p.Value > CommunalSeconds).Select(p => p.Key).ToList()) users.Remove(stale);
        var communal = users.Keys.Any(id => id != who.Id);
        users[who.Id] = Elapsed;
        return communal;
    }

    /// <summary>The vocation's experience for a craft (a quarter more when communal); a note when its level rose.</summary>
    private string? TeachVocation(SavedCharacter who, string vocation, uint amount)
    {
        var before = VocationLevel(who.VocationXp.GetValueOrDefault(vocation));
        who.VocationXp[vocation] = checked(who.VocationXp.GetValueOrDefault(vocation) + amount);
        var after = VocationLevel(who.VocationXp[vocation]);
        return after > before ? $"Your {vocation} is now level {after}." : null;
    }

    /// <summary>A better make: one or two quality more (at most 3), and its name.</summary>
    private static (int Quality, string Name) Mutate(string vocation, int quality, string name)
    {
        var gain = Random.Shared.Next(100) < 25 ? 2 : 1;
        var raised = Math.Min(3, quality + gain);
        var word = gain == 2 ? "Masterwork" : vocation switch { "Weaponcraft" => "Keen", "Armorcraft" => "Sturdy", "Tailoring" => "Fine", "Jewelcraft" => "Brilliant", _ => "Potent" };
        return (raised, $"{word} {name}");
    }

    private bool HandleVocationCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || client.Playing is not { } who) return false;
        void Tell(string line) => client.Send(Script2002.Chat(line, 8));
        switch (words[0].ToLowerInvariant())
        {
            case "@vocations":
                Tell($"Craft experience (CXP): {who.CraftExperience:#,0}, separate from combat experience and skill credits. " +
                    "Practice automatically raises the relevant vocation.");
                Tell("Vocations: " + string.Join("; ", Vocations.Select(v => $"{v} level {VocationLevel(who.VocationXp.GetValueOrDefault(v))} " +
                    $"({who.VocationXp.GetValueOrDefault(v)} CXP)")) + ".");
                return true;
            // The game's own craft skills, as the Craft tab holds them (NativeCraft.cs, build 227); "all" lists the ones not yet learnt too.
            case "@craftskills":
            {
                var skills = _world?.Population.Crafting.NativeSkills.Values.OrderBy(s => s.Name).ToList() ?? [];
                if (skills.Count == 0) { Tell("This world has no Legions craft skills (@vocations shows its crafting)."); return true; }
                var all = words.Length > 1 && words[1].Equals("all", StringComparison.OrdinalIgnoreCase);
                Tell($"Craft skills (the Craft tab): your free pool holds {who.AvailableCraftExperience:#,0} craft experience ({who.TotalCraftExperience:#,0} earned in all). " +
                    "Crafting and gathering teach the skill used four fifths of what they give and put a fifth into the pool; the tab's raise spends the pool on any skill's next level.");
                var now = DateTimeOffset.UtcNow;
                var shown = skills.Where(s => all || who.CraftSkills.ContainsKey(s.Id)).Select(s =>
                {
                    var state = who.CraftSkills.GetValueOrDefault(s.Id);
                    var level = state?.Level ?? 0;
                    var rate = NativeCraft.LearningPercent(who, s, now);
                    return $"{s.Name} {level}" + (level < s.MaximumLevel ? $" ({state?.Experience ?? 0:#,0}/{s.Cost(level):#,0} toward {level + 1})" : " (its highest)") +
                        (rate < 100 ? $", learning at {rate}% today" : "");
                }).ToList();
                if (shown.Count == 0) Tell("No craft skill learnt yet: craft, gather, or press a skill's raise in the Craft tab (@craftskills all lists every one).");
                else foreach (var chunk in shown.Chunk(9)) Tell(string.Join("; ", chunk) + ".");
                return true;
            }
            case "@extract" when words.Length == 2 && int.TryParse(words[1], out var n):
            {
                var bag = who.Items.Where(i => i.Equipped == 0).ToList();
                if (n < 1 || n > bag.Count) { Tell("Use @extract N, N an item's number in @items."); return true; }
                var item = bag[n - 1];
                if (item.GradeBonus <= 0 || item.Bonded || item.Quest != 0) { Tell($"{item.Name} has no quality or treasure grade to extract (or is attuned)."); return true; }
                var motes = (uint)item.GradeBonus;
                var binder = item.LootGrade > 0 ? RelicMote : ChorizitedMote;
                var materials = _world?.Population.Crafting.Materials;
                if (materials is null || !materials.TryGetValue(PyrealMote, out var pyreal) || !materials.TryGetValue(binder, out var other))
                { Tell("The extraction materials are unavailable."); return true; }
                var requiredSlots = (MaterialStack(bag, pyreal, motes, item.Id) is null ? 1 : 0) +
                    (MaterialStack(bag, other, 1, item.Id) is null ? 1 : 0);
                if (bag.Count - 1 + requiredSlots > Backpack.Capacity)
                { Tell("Make room for both kinds of motes before extracting."); return true; }
                who.Items.Remove(item);
                client.Send(DestroyObject(item.Id, item.InstanceFor(who)));
                AddMaterial(client, who, PyrealMote, motes);
                AddMaterial(client, who, binder, 1);
                var yields = $"{motes} {pyreal.Name} and 1 {other.Name}";
                _characters.Save();
                RefreshPack(client, who);
                Tell($"You break {item.Name} down: {yields}. @imbue N at a forge spends them to raise another thing's quality.");
                Log.Info($"Crafting: {who.Name} extracted {item.Name} into {yields}.");
                return true;
            }
            case "@imbue" when words.Length == 2 && int.TryParse(words[1], out var n):
            {
                if (NearForge(who) is null) { Tell("Imbuing needs a forge: stand at a Communal Forge (beside a town vendor)."); return true; }
                var bag = who.Items.Where(i => i.Equipped == 0).ToList();
                if (n < 1 || n > bag.Count) { Tell("Use @imbue N, N an item's number in @items."); return true; }
                var item = bag[n - 1];
                if ((item.Mask & Apparel.AllSlots) == 0) { Tell($"Only weapons, armour and jewels take quality; {item.Name} does not."); return true; }
                if (item.CraftQuality >= 3) { Tell($"{item.Name} already has the most quality a thing can hold."); return true; }
                var pyreal = who.Items.FirstOrDefault(i => i.Equipped == 0 && i.CraftTrait == PyrealMote && i.Quantity >= 1 && !IsManual(i));
                var binder = who.Items.FirstOrDefault(i => i.Equipped == 0 && (i.CraftTrait == RelicMote || i.CraftTrait == ChorizitedMote) && i.Quantity >= 1);
                if (pyreal is null || binder is null) { Tell("Imbuing spends 1 Pyreal Mote and 1 Relic or Chorizite Mote (@extract gives them; some stones do too)."); return true; }
                foreach (var stack in new[] { pyreal, binder })
                {
                    stack.Quantity--;
                    if (stack.Quantity == 0) { who.Items.Remove(stack); client.Send(DestroyObject(stack.Id, stack.InstanceFor(who))); }
                    else RefreshCraftItem(client, stack, true);
                }
                item.CraftQuality++;
                RefreshCraftItem(client, item, true);
                _characters.Save();
                RefreshPack(client, who);
                Tell($"You imbue {item.Name}: quality {item.CraftQuality} (+{item.CraftQuality} weapon damage or armour).");
                return true;
            }
        }
        return false;
    }

    // ---- the Arwic Crafting Hall (1 December 2026, your "add a crafting area at Arwic, to be able to craft at that place, all sorts of crafts") ----

    /// <summary>The Hall's forges: four stations on open land a few steps west of Arwic's heart, one for each branch of the craft.</summary>
    private readonly List<ulong> _hall = new();
    private const ulong FirstHallForge = FirstForge | 0x1000UL;

    private static readonly (string Name, string Branch)[] HallStations =
    [
        ("Hall Forge of Weaponcraft", "swords, bows, staves, shields and the metal sets of arms (copper, iron, silver, steel and gold)"),
        ("Hall Forge of Armorcraft", "hauberks, helms, boots, gauntlets and the fifty named sets of armour"),
        ("Hall Forge of Toolmaking", "pickaxes, chisels, mattocks, hatchets and the other tools (Toolmaking)"),
        ("Hall Forge of Alchemy and Jewelcraft", "vials, draughts, rings and talismans"),
    ];

    /// <summary>
    /// At start-up: the Crafting Hall beside Arwic. Standing within reach of any of its forges opens every recipe the server can make
    /// (the 2002 recipes whose mastery would unlock them, the armoury's sets and every metal, the tools), and its forges sell every
    /// material (@material NAME COUNT), halve a craft's failures and add the communal bonus like any Communal Forge.
    /// </summary>
    private int PlaceCraftingHall()
    {
        if (_world is null) return 0;
        var population = _world.Population;
        if (!StartArea.CraftingHall) { Log.Info("Crafting Hall: left out (content/start-area.json: the start area is clear of forges)."); return 0; }
        if (Events.Towns.FirstOrDefault(t => t.Name.Contains("Arwic", StringComparison.OrdinalIgnoreCase)) is not { } town) return 0;
        // Four stations in a row, 4 m apart, 16 to 26 m from the town's heart: the first direction (west, then either side of it) where
        // all four stand on open land.
        for (var attempt = 0; attempt < 36; attempt++)
        {
            var angle = MathF.PI + (attempt % 2 == 0 ? 1 : -1) * (attempt / 2) * (MathF.PI / 18);
            var radius = 16f + (attempt / 12) * 5f;
            var spots = new List<Placement>();
            for (var k = 0; k < HallStations.Length; k++)
            {
                var along = (k - (HallStations.Length - 1) / 2f) * 4f;
                var dx = radius * MathF.Cos(angle) - along * MathF.Sin(angle); var dy = radius * MathF.Sin(angle) + along * MathF.Cos(angle);
                var (cell, x, y) = OutdoorGrid.Offset(town.Cell, town.X, town.Y, dx, dy);
                if (population.Surfaces.OpenLand(cell, x, y) is not { } spot) break;
                spots.Add(spot);
            }
            if (spots.Count < HallStations.Length) continue;
            for (var k = 0; k < spots.Count; k++)
            {
                var id = FirstHallForge | (uint)k;
                if (population.Actors.ContainsKey(id)) continue;
                var forge = new WorldActor
                {
                    Id = id, Entity = ForgeContainerEntity, Visual = ForgeLook, Type = ChestType, Name = HallStations[k].Name,
                    At = spots[k] with { Heading = 192 }, SpawnAt = spots[k] with { Heading = 192 }, Scale = 1, Orientation = [1, 0, 0, 0],
                    Description = $"A forge of Arwic's Crafting Hall: every recipe is open here, and it sells every material (@materials, @material NAME COUNT): {HallStations[k].Branch}.",
                };
                population.Add(forge); _forges.Add(id); _hall.Add(id);
            }
            Log.Info($"Crafting Hall: {_hall.Count} forges beside Arwic ({string.Join(", ", HallStations.Select(s => s.Name))}), {radius:0} m from the town's heart.");
            return _hall.Count;
        }
        Log.Warn("Crafting Hall: no open land was found for four forges beside Arwic.");
        return 0;
    }

    /// <summary>Whether this character stands at the Crafting Hall (within a forge's reach of one of its forges): every recipe is open there.</summary>
    private bool AtCraftingHall(SavedCharacter who)
    {
        if (_world is null || _hall.Count == 0) return false;
        var here = Position(who);
        return _hall.Any(id => _world.Population.Actors.TryGetValue(id, out var forge) && WorldPopulation.Distance(here, forge.At) <= ForgeReach);
    }

    /// <summary>A recipe the character may make now: its own to make by mastery, or open to all at the Crafting Hall.</summary>
    private bool RecipeOpen(CraftCatalog catalog, SavedCharacter who, CraftRecipe recipe) => catalog.Unlocked(who, recipe) || AtCraftingHall(who);

    /// <summary>Where the Hall stands, in words ("about 20 m west of the town's heart").</summary>
    private string HallWhere()
    {
        if (_hall.Count == 0 || _world is null || Events.Towns.FirstOrDefault(t => t.Name.Contains("Arwic", StringComparison.OrdinalIgnoreCase)) is not { } town) return "";
        var forge = _world.Population.Actors.GetValueOrDefault(_hall[0]);
        if (forge is null) return "";
        var heart = new Placement(town.Cell, town.X, town.Y, town.Z, 0);
        var metres = WorldPopulation.Distance(heart, forge.At);
        if (!float.IsFinite(metres)) return "";
        var (n1, e1) = MapCoordinates(heart); var (n2, e2) = MapCoordinates(forge.At);
        return $"about {Math.Round(metres / 5) * 5:0} m {WorldEventsContent.Compass((e2 - e1) * MapUnit, (n2 - n1) * MapUnit)} of Arwic's heart";
    }

    /// <summary>
    /// <c>@tp hall</c> and <c>@goto hall</c> (also "crafting", "crafting hall"): beside the Crafting Hall's first forge. False when the
    /// words are not these.
    /// </summary>
    private bool TeleportToCraftingHall(Connection client, SavedCharacter character, string wanted)
    {
        if (wanted.Trim().ToLowerInvariant() is not ("hall" or "crafting" or "crafting hall" or "craft hall" or "crafters" or "arwic crafting hall")) return false;
        if (_hall.Count == 0 || _world is null || _world.Population.Actors.GetValueOrDefault(_hall[0]) is not { } first)
        { client.Send(Script2002.Chat("This world has no Crafting Hall.")); return true; }
        var beside = OutdoorGrid.Offset(first.At.Cell, first.At.X, first.At.Y, 0, -2) is var (cell, x, y) ? new Placement(cell, x, y, first.At.Z, 0) : first.At;
        var landed = _world.Population.Surfaces.NearestGround(beside) ?? beside;
        Relocate(client, landed);
        RememberPlace(character, "crafting hall", "Arwic Crafting Hall", landed);
        client.Send(Script2002.Chat($"You travel to the Crafting Hall of Arwic, {HallWhere()}: {_hall.Count} forges, every recipe open, every material sold.", 8));
        return true;
    }
}
