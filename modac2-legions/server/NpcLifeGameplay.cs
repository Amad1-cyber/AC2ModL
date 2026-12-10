// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's NPCs at work (see <see cref="NpcLifeContent"/>, <c>content/npc-life.json</c>): every hunt whose giver is placed
/// is offered (a hunt for creatures the 2002 world does not have is given a stand-in of similar level near its giver, and its
/// text says so); the reference catalog's vendors sell what the content file lists, from items the 2002 data can show; people
/// greet a player who walks up to them, and residents with nothing else to offer talk. At the host's request this grants the
/// reference catalog's quests and gives its vendors stock; before 0.4.20 reconstructed NPCs deliberately had neither.
/// </summary>
internal sealed partial class GameServer
{
    private NpcLifeContent _npcLife = NpcLifeContent.Empty;
    private readonly HashSet<uint> _huntGivers = new();

    private static NpcLifeContent LoadNpcLife()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "content", "npc-life.json");
        if (!File.Exists(path)) { Log.Info("NPC life: no content/npc-life.json, so NPCs keep to their own text (no greetings or authored stock)."); return NpcLifeContent.Empty; }
        try { return NpcLifeContent.Parse(File.ReadAllText(path), problem => Log.Warn("NPC life: " + problem)); }
        catch (JsonException ex)
        {
            Log.Warn($"NPC life: content/npc-life.json could not be read ({ex.Message}); NPCs keep to their own text.");
            return NpcLifeContent.Empty;
        }
    }

    /// <summary>Once, when the server starts: stand-ins for hunts, the vendors' stock, and what each person says it does.</summary>
    private void ActivateNpcs()
    {
        if (_world is null) return;
        _npcLife = LoadNpcLife();
        var population = _world.Population;
        var npcs = population.Actors.Values.Where(a => a.IsNpc).ToList();

        // Hunts for creatures this world does not have: a stand-in kind of similar level, near the giver.
        var creatures = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary)
            .Select(a => (a.Entity, a.Level, a.SpawnAt.Cell, a.SpawnAt.X, a.SpawnAt.Y)).ToList();
        var substituted = 0;
        foreach (var quest in population.HuntsWithoutTargets)
        {
            var giver = npcs.FirstOrDefault(n => WorldPopulation.NpcIdentity(n) == quest.Npc);
            if (giver is null || !OutdoorGrid.IsOutdoor(giver.At.Cell)) continue;
            if (NpcLifeContent.Substitute(quest.Level, (giver.At.Cell, giver.At.X, giver.At.Y), creatures) is not { } stand) continue;
            var kind = population.Actors.Values.First(a => a.IsCreature && a.Entity == stand.Entity);
            var plural = WorldEventsContent.Plural(kind.Name);
            var dx = stand.X - giver.At.X + ((int)(stand.Cell >> 24) - (int)(giver.At.Cell >> 24)) * OutdoorGrid.Block;
            var dy = stand.Y - giver.At.Y + ((int)((stand.Cell >> 16) & 255) - (int)((giver.At.Cell >> 16) & 255)) * OutdoorGrid.Block;
            var where = WorldEventsContent.Roughly(dx, dy, "here");
            population.HuntQuests.Add(quest with
            {
                Title = $"{quest.Title} (in Kingsland: {plural})",
                Text = $"The creatures this hunt was written for never came to this world, so {giver.Name} asks for {quest.Goal} " +
                       $"{plural} instead (level {kind.Level}); the nearest are {where}. Then return to {giver.Name} for your reward.",
                Targets = [stand.Entity]
            });
            substituted++;
        }
        _huntGivers.Clear();
        foreach (var quest in population.HuntQuests) _huntGivers.Add(quest.Npc);

        // The vendors' stock, from items the installed data can show.
        var offers = 0;
        foreach (var shop in _npcLife.Shops)
        {
            var vendors = npcs.Where(n => NpcPopulation.Plain(n.Name).Equals(shop.Vendor, StringComparison.OrdinalIgnoreCase)).ToList();
            if (vendors.Count == 0) { Log.Warn($"NPC life: no NPC named '{shop.Vendor}' is placed, so its shop is not opened."); continue; }
            var stock = shop.Stock.SelectMany(Stock).GroupBy(o => o.Definition).Select(g => g.First()).OrderBy(o => o.Name).ToList();
            foreach (var vendor in vendors)
            {
                vendor.StoreOffers.Clear();
                vendor.StoreOffers.AddRange(stock);
                offers += stock.Count;
            }
        }

        // The Legions data's weapon, armour and shield stores name kinds and levels rather than items (WorldPopulation, "Legions
        // stores"): their vendors carry what the installed data can show of that kind, as the authored shops do.
        var legionsShops = 0;
        foreach (var vendor in npcs.Where(n => n.StoreTitle.Length > 0 && n.StoreOffers.Count == 0))
        {
            var spec = vendor.StoreTitle switch
            {
                "Human Armor" => "wearables:human", "Lugian Armor" => "wearables:lugian", "Tumerok Armor" => "wearables:tumerok",
                "Melee Weapons" or "Missile Weapons" or "Magic Weapons" => "weapons",
                _ => "",
            };
            if (spec.Length == 0) continue;
            var stock = Stock(spec).GroupBy(o => o.Definition).Select(g => g.First()).OrderBy(o => o.Name).ToList();
            if (stock.Count == 0) continue;
            vendor.StoreOffers.AddRange(stock);
            offers += stock.Count;
            legionsShops++;
        }
        if (legionsShops > 0) Log.Info($"NPC life: {legionsShops} Legions weapon and armour vendors stocked with what the installed data can show of their kind.");

        // What a person says it does, for examining it.
        foreach (var npc in npcs.Where(n => n.RebuiltNpc && n.NpcRole != "point"))
        {
            if (npc.StoreOffers.Count > 0) npc.Description = "A trader. Double-click to see what is for sale.";
            else if (_huntGivers.Contains(WorldPopulation.NpcIdentity(npc))) npc.Description = "Has work for adventurers. Double-click to ask about it.";
            else if (npc.Topics.Count == 0) npc.Description = "A resident of Kingsland. Double-click to talk.";
        }
        Log.Info($"NPC life: {population.HuntQuests.Count} hunts offered by {_huntGivers.Count} givers ({substituted} with a stand-in for creatures " +
                 $"this world lacks); {npcs.Count(n => n.StoreOffers.Count > 0)} vendors with {offers} offers; " +
                 $"{npcs.Count(IsPerson)} people greet passers-by.");
    }

    /// <summary>What a stock line names, priced by kind (content/npc-life.json).</summary>
    private IEnumerable<StoreOffer> Stock(string spec)
    {
        var population = _world!.Population;
        uint Price(string kind, uint fallback) => _npcLife.Prices.GetValueOrDefault(kind, fallback);
        StoreOffer Offer(SavedItem item, string kind, uint fallback) => new(item.Entity, Price(kind, fallback), item.Name);
        var colon = spec.IndexOf(':');
        var kindName = colon < 0 ? spec : spec[..colon];
        var which = colon < 0 ? "" : spec[(colon + 1)..];
        SpeciesType? species = which.ToLowerInvariant() switch
        {
            "human" => SpeciesType.Human, "lugian" => SpeciesType.Lugian, "tumerok" => SpeciesType.Tumerok, _ => null
        };
        switch (kindName.ToLowerInvariant())
        {
            case "weapons":
                foreach (var (race, weapons) in population.Weapons)
                    if (species is null || race == species)
                        foreach (var weapon in weapons) yield return Offer(weapon, "weapon", 40);
                break;
            case "wearables":
                foreach (var item in population.Wearables.Values.Where(i => Apparel.IsBody(i.Mask & Apparel.BodySlots) && i.Worn is { Count: > 0 }))
                    if (species is null || item.Worn!.Keys.Any(key => (key & 0xFFF) == (uint)species))
                        yield return Offer(item, "wearable", 30);
                break;
            case "tools": // the game's own gathering tools (MiningGameplay.cs): 10, 30 and 90 gold by grade
                foreach (var (toolEntity, grade) in MiningTools.Select(t => (t.Key, t.Value.Grade)).Concat(Hatchets.Select(h => (h.Key, h.Value))))
                    if (population.ItemTemplates.TryGetValue(toolEntity, out var tool))
                        yield return new StoreOffer(tool.Entity, Price($"tool{grade}", grade switch { 1 => 10u, 2 => 30u, _ => 90u }), tool.Name);
                break;
            case "jewelry":
                foreach (var item in population.Wearables.Values.Where(i => (i.Mask & 0x700) != 0 && (i.Mask & Apparel.BodySlots) == 0))
                    yield return Offer(item, "jewelry", 60);
                break;
            case "item":
                if (uint.TryParse(which.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var entity) &&
                    population.ItemTemplates.TryGetValue(entity, out var single))
                    yield return Offer(single, single.Mask is var m && (m & Apparel.HandSlots) != 0 ? "weapon" : (m & 0x700) != 0 && (m & Apparel.BodySlots) == 0 ? "jewelry" : "wearable", 30);
                break;
        }
    }

    /// <summary>A person rather than a thing: a reconstructed NPC, a vendor, a hunt giver, or one with things to tell.</summary>
    private bool IsPerson(WorldActor npc) =>
        npc.IsNpc && npc.NpcRole != "point" && (npc.RebuiltNpc || npc.StoreOffers.Count > 0 || _huntGivers.Contains(WorldPopulation.NpcIdentity(npc)) || npc.Topics.Count > 0);

    /// <summary>The town an NPC stands in (within 600 m of one of the event towns), or "" elsewhere.</summary>
    private string TownOf(Placement at)
    {
        if (!OutdoorGrid.IsOutdoor(at.Cell)) return "";
        var near = Events.Towns.Select(t => (t.Name, Distance: NpcLifeContent.Apart(at.Cell, at.X, at.Y, t.Cell, t.X, t.Y)))
            .Where(t => t.Distance <= 600).OrderBy(t => t.Distance).FirstOrDefault();
        return near.Name ?? "";
    }

    /// <summary>
    /// Every second for each player: the nearest person within reach who has not greeted them lately says hello, in the
    /// chat as speech. One greeting at a time, and the same person not again for a while, so walking through a crowd stays quiet.
    /// </summary>
    private void GreetNearby(Connection client)
    {
        if (_world is null || _npcLife.GreetMetres <= 0 || client.Playing is not { Health: > 0 } character || Elapsed < client.NextGreeting) return;
        var at = Position(character);
        var again = _npcLife.GreetAgainMinutes * 60;
        var npc = _world.Population.Near(at, _npcLife.GreetMetres)
            .Where(a => IsPerson(a) && client.Visible.Contains(a.Id) &&
                        (!client.GreetedBy.TryGetValue(a.Id, out var last) || Elapsed - last >= again))
            .OrderBy(a => WorldPopulation.Distance(at, a.At)).FirstOrDefault();
        if (npc is null) return;
        var town = TownOf(npc.At);
        var lines = npc.StoreOffers.Count > 0 ? _npcLife.VendorGreetings :
            _huntGivers.Contains(WorldPopulation.NpcIdentity(npc)) ? _npcLife.GiverGreetings : _npcLife.GreetingsFor(town);
        if (lines.Length == 0) return;
        client.GreetedBy[npc.Id] = Elapsed;
        client.NextGreeting = Elapsed + _npcLife.GreetGapSeconds;
        var line = NpcLifeContent.Fill(lines[Random.Shared.Next(lines.Length)], character.Name, npc.Name, town);
        client.Send(Script2002.Chat($"{npc.Name} says, \"{line}\"", 0x10));
    }

    /// <summary>A resident with no task, stock or story of its own: one of the authored lines, in turn.</summary>
    private bool SpeakAsResident(Connection client, WorldActor npc)
    {
        if (!IsPerson(npc) || _npcLife.ResidentLines.Length == 0 || client.Playing is not { } character) return false;
        var index = client.NpcTopicIndex.GetValueOrDefault(npc.Id) % _npcLife.ResidentLines.Length;
        client.NpcTopicIndex[npc.Id] = (index + 1) % _npcLife.ResidentLines.Length;
        var line = NpcLifeContent.Fill(_npcLife.ResidentLines[index], character.Name, npc.Name, TownOf(npc.At));
        client.Send(Script2002.Chat($"{npc.Name} says, \"{line}\"", 0x10));
        return true;
    }
}
