// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Wood and butchery (0.4.75, the crafting list's "Mining, wood/resource harvesting and butchery with valid nodes, yields and
/// depletion"; mining is MiningGameplay.cs). The 2002 data has the hatchets (Lesser, plain and Greater) and their motion (Craft_Hatchet
/// 0x4100014A) but no tree a player can use (its trees are the land's scenery) and no hides or meat, so:
/// <list type="bullet">
/// <item><c>@chop</c>, a hatchet in hand, out of doors: a swing at the trees about (<see cref="ChopSeconds"/>), then Wood, 2 to 5 units
/// by the hatchet's grade, and now and then Elariwood. Each stretch of land (a landblock) gives <see cref="ChopsPerStretch"/> times, then is
/// cut back for <see cref="WoodRegrowSeconds"/>.</item>
/// <item><c>@butcher</c>, something in hand, beside a beast just slain (not a humanoid: those leave heads and parts, BodyPartsGameplay.cs):
/// Raw Meat, more from bigger beasts, once a carcass. Raw Meat feeds a little; <c>@cook</c> roasts it into Roasted Meat, which feeds more.</item>
/// </list>
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>The 2002 game's hatchets and their grade (1 Lesser, 2 plain, 3 Greater).</summary>
    internal static readonly Dictionary<uint, int> Hatchets = new() { [0x47001122] = 1, [0x4700111E] = 2, [0x47001119] = 3 };
    private const uint WoodMaterial = 0x10050000, ElariwoodMaterial = 0x10050001, ChopMotion = 0x4100014A;
    private const int ChopsPerStretch = 6;
    private const float ChopSeconds = 3, WoodRegrowSeconds = 600, ButcherReach = 5, CarcassSeconds = 300;
    internal const string RawMeat = "Raw Meat";

    /// <summary>Each stretch of land's chops left and, once cut back, when its wood has grown again (by landblock).</summary>
    private readonly Dictionary<uint, (int Left, float RegrowAt)> _woods = new();
    /// <summary>Carcasses already butchered, until when (a creature's next life is a new carcass).</summary>
    private readonly Dictionary<ulong, float> _butchered = new();

    private bool HandleGatherCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (command.Equals("@chop", StringComparison.OrdinalIgnoreCase)) { Chop(client); return true; }
        if (command.Equals("@butcher", StringComparison.OrdinalIgnoreCase)) { Butcher(client); return true; }
        if (command.Equals("@survey", StringComparison.OrdinalIgnoreCase) || command.StartsWith("@survey ", StringComparison.OrdinalIgnoreCase))
        { SurveyResources(client, command[7..].Trim()); return true; }
        return false;
    }

    private void SurveyResources(Connection client, string filter)
    {
        if (client.Playing is not { Health: > 0 } who || _world is null) return;
        const float range = 250;
        var here = Position(who);
        var (north, east) = MapCoordinates(here);
        var sites = _world.Population.Mines
            .Select(id => _world.Population.Actors.GetValueOrDefault(id)).OfType<WorldActor>()
            .Select(actor => (Actor: actor, Distance: WorldPopulation.Distance(here, actor.At)))
            .Where(site => site.Distance <= range)
            .Select(site => (site.Actor, site.Distance, Kind: MineKindOf(site.Actor)))
            .Where(site => site.Kind is { } kind && (kind.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                MaterialName(kind.Mineral).Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(site => site.Distance).ThenBy(site => site.Actor.Id).Take(5).ToArray();
        if (sites.Length == 0)
        {
            var wanted = filter.Length == 0 ? "" : $" matching '{filter}'";
            client.Send(Script2002.Chat($"No resource sites{wanted} within {range:0} m.", 8));
            return;
        }
        foreach (var (actor, distance, kind) in sites)
        {
            var (siteNorth, siteEast) = MapCoordinates(actor.At);
            var bearing = WorldEventsContent.Compass((siteEast - east) * MapUnit, (siteNorth - north) * MapUnit);
            var location = distance <= MineReach ? "within reach" : $"{distance:0} m {bearing}";
            var state = _mines.GetValueOrDefault(actor.Id, (Charges: MineCharges, RegrowAt: 0f));
            var status = state.Charges <= 0 && Elapsed < state.RegrowAt
                ? $"worked out for {Math.Ceiling((state.RegrowAt - Elapsed) / 60):0} min"
                : $"{(state.Charges > 0 ? state.Charges : MineCharges)} uses left";
            client.Send(Script2002.Chat($"{kind!.Name} ({MaterialName(kind.Mineral)}), {location}, {status}.", 8));
        }
    }

    private void Chop(Connection client)
    {
        if (client.Playing is not { Health: > 0 } who) return;
        void Tell(string text) => client.Send(Script2002.Chat(text, 8));
        var held = who.Items.FirstOrDefault(i => i.Equipped == 0x40);
        if (held is null || !Hatchets.ContainsKey(held.Entity)) { Tell("Hold a hatchet (any trader sells them) and say @chop where trees grow."); return; }
        var here = Position(who);
        if (!OutdoorGrid.IsOutdoor(here.Cell)) { Tell("There are no trees to cut indoors."); return; }
        if (client.Attacking || InCombat(client, who)) { Tell("Leave the fight before you cut wood."); return; }
        if (client.MiningStone != 0 || client.ChopDoneAt > 0) { Tell("You are already at work."); return; }
        var block = here.Cell >> 16;
        var wood = _woods.GetValueOrDefault(block, (Left: ChopsPerStretch, RegrowAt: 0f));
        if (wood.Left <= 0 && Elapsed < wood.RegrowAt)
        { Tell($"The trees here are cut back: another stretch of land has wood, or this one in {Math.Ceiling((wood.RegrowAt - Elapsed) / 60):0} minute(s)."); return; }
        client.ChopLandblock = block;
        client.ChopDoneAt = Elapsed + ChopSeconds;
        var visual = Appearance.Find(who.Species, who.Sex)?.Visual ?? 0;
        if (_world?.Population.Animations.Supports(visual, client.CombatMode, ChopMotion) == true)
            BroadcastPlayer(client, Behavior(who.Id, who.Instance, ++client.BehaviorStamp, ChopMotion));
        Tell($"You swing your {held.Name} at the nearest tree...");
    }

    /// <summary>Each tick (with the mining): a finished chop's wood.</summary>
    private void TickChopping()
    {
        foreach (var client in _clients.Values.Where(c => c.ChopDoneAt > 0 && Elapsed >= c.ChopDoneAt).ToList())
        {
            client.ChopDoneAt = 0;
            if (client.Playing is not { Health: > 0 } who) continue;
            var here = Position(who);
            var block = here.Cell >> 16;
            if (who.Items.FirstOrDefault(i => i.Equipped == 0x40) is not { } held || !Hatchets.TryGetValue(held.Entity, out var grade) ||
                !OutdoorGrid.IsOutdoor(here.Cell) || client.ChopLandblock != block || client.Attacking || InCombat(client, who))
            { client.Send(Script2002.Chat("You stopped cutting wood.", 8)); continue; }
            var stretch = _woods.GetValueOrDefault(block, (Left: ChopsPerStretch, RegrowAt: 0f));
            if (stretch.Left <= 0 && Elapsed < stretch.RegrowAt)
            { client.Send(Script2002.Chat("The trees here were cut back before you finished.", 8)); continue; }
            var units = (uint)(grade + 1 + Random.Shared.Next(2));
            var rare = Random.Shared.Next(100) < 8 + grade * 2;
            var quality = RollGatheredQuality(who, "Woodcutting", grade);
            var found = new List<string>();
            if (AddMaterial(client, who, WoodMaterial, units, quality) is { } wood) found.Add($"{units} {wood}");
            if (rare && AddMaterial(client, who, ElariwoodMaterial, 1, quality) is { } elariwood) found.Add($"1 {elariwood}");
            if (found.Count == 0)
            { client.Send(Script2002.Chat("Your backpack is full: you leave the wood where it fell.", 8)); continue; }
            var lesson = TeachVocation(who, "Woodcutting", 10);
            if (TeachGatheringSkill(client, who, "Mining: Wood") is { } craftLesson) lesson = lesson is null ? craftLesson : $"{lesson} {craftLesson}";
            stretch.Left = (stretch.Left <= 0 ? ChopsPerStretch : stretch.Left) - 1;
            if (stretch.Left <= 0) stretch.RegrowAt = Elapsed + WoodRegrowSeconds;
            _woods[block] = stretch;
            _characters.Save();
            client.Send(Script2002.Chat($"You cut {string.Join(" and ", found)}{(rare ? " (a rare find!)" : "")}." +
                  (stretch.Left <= 0 ? $" The trees here are cut back for {WoodRegrowSeconds / 60:0} minutes." : "") +
                  (lesson is null ? "" : $" {lesson}"), 8));
        }
    }

    private static void StopGathering(Connection client, bool notify)
    {
        if (client.MiningStone == 0 && client.ChopDoneAt == 0) return;
        if (notify) client.Send(Script2002.Chat(client.MiningStone != 0 ? "You stopped mining." : "You stopped cutting wood.", 8));
        client.MiningStone = 0;
        client.ChopDoneAt = 0;
    }

    private void Butcher(Connection client)
    {
        if (client.Playing is not { Health: > 0 } who || _world is null) return;
        void Tell(string text) => client.Send(Script2002.Chat(text, 8));
        if (who.Items.FirstOrDefault(i => i.Equipped == 0x40) is null) { Tell("Hold a blade, an axe or a hatchet to butcher a beast."); return; }
        if (InCombat(client, who)) { Tell("Not in the middle of a fight."); return; }
        foreach (var (id, until) in _butchered.Where(p => p.Value < Elapsed).ToList()) _butchered.Remove(id);
        var here = Position(who);
        var carcass = _world.Population.Actors.Values
            .Where(a => a.IsCreature && a.Health == 0 && !IsHumanoid(a) && client.Visible.Contains(a.Id) && !_butchered.ContainsKey(a.Id) &&
                        WorldPopulation.Distance(here, a.At) <= ButcherReach)
            .MinBy(a => WorldPopulation.Distance(here, a.At));
        if (carcass is null) { Tell($"Stand beside a beast you have slain (within {ButcherReach:0} m) to butcher it; humanoids leave heads and parts instead."); return; }
        if (ConsumableTemplate(RawMeat) is not { } meat) { Tell("Butchery is not set up on this world (content/consumables.json has no Raw Meat)."); return; }
        var pieces = (int)Math.Clamp(1 + carcass.Level / 20, 1, 4);
        if (who.Items.Count(i => i.Equipped == 0) + pieces > Backpack.Capacity) { Tell("Your backpack is full."); return; }
        _butchered[carcass.Id] = Elapsed + CarcassSeconds;
        for (var i = 0; i < pieces; i++)
        {
            var cut = new SavedItem { Id = NextCharacterItemId(who), Entity = meat.Entity, Visual = meat.Visual, Implement = meat.Implement,
                Mask = meat.Mask, Hand = meat.Hand, Name = meat.Name };
            cut.TakeDefinitionFrom(meat);
            cut.Authored = true; cut.Text = meat.Text;
            if (_ownIcons.TryGetValue(cut.Name, out var icon)) cut.Icon = icon;
            who.Items.Add(cut);
            client.Send(Script2002.Item(who, cut));
        }
        var lesson = TeachVocation(who, "Butchery", 10);
        if (TeachGatheringSkill(client, who, "Butchery", carcass.Level) is { } craftLesson) lesson = lesson is null ? craftLesson : $"{lesson} {craftLesson}";
        _characters.Save();
        RefreshPack(client, who);
        Tell($"You butcher the {carcass.Name}: {pieces} {RawMeat}. Eat it as it is, or roast it (@cook) to feed you more." +
             (lesson is null ? "" : $" {lesson}"));
    }

    /// <summary>One of content/consumables.json's items by name, as the vendors sell it; null if the world has none.</summary>
    private SavedItem? ConsumableTemplate(string name) =>
        _world?.Population.ItemTemplates.Where(t => t.Key >= ConsumableOfferBase && t.Key < ConsumableOfferBase + 0x100 && t.Value.Name == name)
            .Select(t => t.Value).FirstOrDefault();
}
