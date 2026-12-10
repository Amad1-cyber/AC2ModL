// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;

namespace MODAC2.Server;

/// <summary>
/// The live world in play (see <see cref="LiveWorld"/>): the arrived updates' quests and equipment, the balancing (players' and
/// creatures' damage, experience, named skills' effects), community events (told to everyone as they start and end; more
/// experience and loot while on; a gathering boss), what a player is told on entering the world, and <c>@update</c> and
/// <c>@events</c>. An update that arrives while the server runs brings its quests, equipment and balancing at once; its new
/// camps, dungeons and clearings come with the next start of the world.
/// </summary>
internal sealed partial class GameServer
{
    private LiveWorld Live => _world?.Population.Live ?? LiveWorld.Empty;
    private LiveWorld.Balance _balance = LiveWorld.Neutral;
    private readonly HashSet<string> _communityStarted = new(), _communityEnded = new();
    private float _nextLiveCheck;
    private int _liveArrived;
    private DateOnly _liveDay;

    /// <summary>Once, when the server starts (after the NPCs are at work): the arrived updates' quests, equipment and balancing.</summary>
    private void ActivateLiveWorld()
    {
        if (_world is null) return;
        _liveDay = LiveWorld.Today;
        var arrived = Live.Arrived(_liveDay).ToList();
        var (quests, items) = ApplyLiveContent(arrived);
        _liveArrived = arrived.Count;
        _balance = Live.BalanceOn(_liveDay);
        // Events already on when the world starts are told to each arrival, not announced as if they had just begun.
        foreach (var e in Live.Active(LiveWorld.Now)) _communityStarted.Add(e.Title);
        if (Live.Updates.Count > 0)
            Log.Info($"Live world: update {Live.Current(_liveDay)?.Number.ToString() ?? "none yet"}; {quests} quest(s) and {items} piece(s) of new equipment; " +
                     $"balancing: players' damage x{_balance.PlayerDamage:0.##}, creatures' x{_balance.CreatureDamage:0.##}, experience x{_balance.Experience:0.##}" +
                     $"{string.Concat(_balance.Skills.Select(s => $", {s.Key} x{s.Value:0.##}"))}; community events: {Live.Active(LiveWorld.Now).Count()} on now, " +
                     $"{Live.Upcoming(LiveWorld.Now).Count()} to come.");
    }

    /// <summary>Hunts from people already placed, and items for vendors and creatures' loot, of the given updates.</summary>
    private (int Quests, int Items) ApplyLiveContent(IEnumerable<LiveWorld.Update> updates)
    {
        var population = _world!.Population;
        int quests = 0, items = 0;
        foreach (var update in updates)
        {
            for (var q = 0; q < update.Quests.Count; q++)
            {
                var plan = update.Quests[q];
                var id = 0x4C000000u | ((uint)update.Number << 8) | (uint)q;
                if (population.HuntQuests.Any(h => h.Id == id)) continue;
                var giver = population.Actors.Values.Where(a => a.IsNpc && NpcPopulation.Plain(a.Name).Equals(plan.Giver, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Id);
                var targets = population.Actors.Values.Where(a => a.IsCreature && a.Name.Equals(plan.Kind, StringComparison.OrdinalIgnoreCase)).Select(a => a.Entity).Distinct().ToArray();
                var kind = plan.Type switch { "collect" => QuestGoal.Collect, "warden" => QuestGoal.Warden, "escort" => QuestGoal.Escort, _ => QuestGoal.Kill };
                if (giver is null || kind is not (QuestGoal.Warden or QuestGoal.Escort) && targets.Length == 0)
                { Log.Warn($"Live world: '{plan.Title}' is left out: {(giver is null ? $"no NPC named {plan.Giver} is placed" : $"no {plan.Kind} is in this world")}."); continue; }
                // An escort's destination: the named place, on its ground.
                Placement? destination = null;
                if (kind == QuestGoal.Escort && Live.PlaceNamed(plan.To) is { } place)
                {
                    var at = new Placement(place.Cell, place.X, place.Y, place.Z, 0);
                    destination = population.Surfaces.NearestGround(at) ?? at;
                }
                var reward = plan.Reward;
                if (reward != 0 && !population.ItemTemplates.ContainsKey(reward))
                { Log.Warn($"Live world: '{plan.Title}' rewards item 0x{reward:X8}, which this game's data cannot draw: experience only."); reward = 0; }
                var after = plan.After.Length > 0 ? population.HuntQuests.FirstOrDefault(h => h.Title.Equals(plan.After, StringComparison.OrdinalIgnoreCase))?.Id ?? 0 : 0;
                if (plan.After.Length > 0 && after == 0) Log.Warn($"Live world: '{plan.Title}' comes after '{plan.After}', which is not a quest of this world.");
                population.HuntQuests.Add(new HuntQuest(id, WorldPopulation.NpcIdentity(giver), plan.Title, plan.Text, kind is QuestGoal.Warden or QuestGoal.Escort ? 1 : plan.Goal,
                    plan.Level, after, 0, plan.RepeatMinutes * 60, plan.XpPercent * 100, 1_000_000, targets,
                    kind, plan.Item, plan.Chance, plan.Dungeon, reward, plan.Chapter, plan.Kingdom,
                    reward != 0 ? plan.RewardName : "", plan.RewardText, plan.RewardArmour, plan.RewardXpBonus, plan.Once)
                    { Destination = destination, DestinationName = plan.To, Radius = plan.Metres });
                _huntGivers.Add(WorldPopulation.NpcIdentity(giver));
                if (giver.RebuiltNpc && giver.StoreOffers.Count == 0) giver.Description = "Has work for adventurers. Double-click to ask about it.";
                quests++;
            }
            foreach (var plan in update.Equipment)
            {
                if (!population.ItemTemplates.TryGetValue(plan.Item, out var item))
                { Log.Warn($"Live world: item 0x{plan.Item:X8} is not one this game's data can draw, so '{update.Title}' leaves it out."); continue; }
                if (plan.Vendor is { } vendorName)
                {
                    var vendors = population.Actors.Values.Where(a => a.IsNpc && NpcPopulation.Plain(a.Name).Equals(vendorName, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (vendors.Count == 0) Log.Warn($"Live world: no NPC named {vendorName} is placed to sell {item.Name}.");
                    foreach (var vendor in vendors.Where(v => v.StoreOffers.All(o => o.Definition != item.Entity)))
                        vendor.StoreOffers.Add(new StoreOffer(item.Entity, plan.Price, item.Name));
                    if (vendors.Count > 0) items++;
                }
                if (plan.LootKind is { } kind)
                {
                    var entities = population.Actors.Values.Where(a => a.IsCreature && a.Name.Equals(kind, StringComparison.OrdinalIgnoreCase)).Select(a => a.Entity).Distinct().ToList();
                    if (entities.Count == 0) Log.Warn($"Live world: no {kind} is in this world to carry {item.Name}.");
                    foreach (var entity in entities)
                    {
                        if (!population.LootBundles.TryGetValue(entity, out var bundles))
                        {
                            // A kind that dropped from its kin's table keeps that table and gains the new item beside it.
                            bundles = population.LootKin.TryGetValue(entity, out var kin) && population.LootBundles.TryGetValue(kin, out var kinBundles) ? [.. kinBundles] : [];
                            population.LootBundles[entity] = bundles;
                        }
                        bundles.Add(new ObservedLootBundle(plan.Weight, [item]));
                    }
                    if (entities.Count > 0) items++;
                }
            }
        }
        return (quests, items);
    }

    // ---- balancing and community events in play -----------------------------------------------------------------------------

    /// <summary>The experience factor of kills now: the best of the community events on now and the world objectives' rewards.</summary>
    private float CommunityExperience() => Math.Max(Live.Active(LiveWorld.Now).Select(e => e.Experience).DefaultIfEmpty(1).Max(), ObjectiveExperience().Factor);

    /// <summary>What gives the experience factor now, for the kill message: the best community event's title, or the objective's.</summary>
    private string ExperienceSource()
    {
        var best = Live.Active(LiveWorld.Now).OrderByDescending(e => e.Experience).FirstOrDefault();
        var (factor, objective) = ObjectiveExperience();
        return objective is not null && factor > (best?.Experience ?? 1) ? objective : best?.Title ?? objective ?? "";
    }
    private int CommunityLoot() => Live.Active(LiveWorld.Now).Select(e => e.Loot).DefaultIfEmpty(1).Max();

    /// <summary>The experience a kill gives: the creature's, by the balancing and any community event on now.</summary>
    private uint KillExperience(WorldActor actor) => (uint)Math.Max(1, Math.Round(actor.Xp * _balance.Experience * CommunityExperience()));

    /// <summary>A player's blow after the balancing.</summary>
    private uint BalancedPlayerDamage(uint damage) => (uint)Math.Max(1, Math.Round(damage * _balance.PlayerDamage));

    /// <summary>A creature's blow after the balancing.</summary>
    private uint BalancedCreatureDamage(uint damage) => (uint)Math.Max(1, Math.Round(damage * _balance.CreatureDamage));

    /// <summary>A skill's effect after the balancing of that skill (by its name).</summary>
    private int Balanced(SkillDefinition skill, int change) =>
        _balance.Skills.TryGetValue(skill.Name, out var factor) ? (int)Math.Round(change * factor) : change;

    /// <summary>Every few seconds: community events starting and ending, and an update arriving with a new day.</summary>
    private void TickLiveWorld(float elapsed)
    {
        if (elapsed < _nextLiveCheck || _world is null || Live.Updates.Count == 0) return;
        _nextLiveCheck = elapsed + 5;
        RenewObjectives();
        var now = LiveWorld.Now;
        if (LiveWorld.Today != _liveDay)
        {
            _liveDay = LiveWorld.Today;
            var arrived = Live.Arrived(_liveDay).ToList();
            if (arrived.Count > _liveArrived)
            {
                ApplyLiveContent(arrived.Skip(_liveArrived));
                _liveArrived = arrived.Count;
                _balance = Live.BalanceOn(_liveDay);
                var update = arrived[^1];
                AnnounceToAll($"A new Kingsland update has arrived: {update.Title}. Its quests, equipment and balancing are here now; its new places " +
                              "open with the world's next start. @update says what is new.");
                Log.Info($"Live world: update {update.Number}, {update.Title}, arrived.");
            }
        }
        var active = Live.Active(now).ToList();
        foreach (var e in active.Where(e => _communityStarted.Add(e.Title)))
        {
            AnnounceToAll($"{e.Title} has begun! {e.Text} ({Bonuses(e)}) Until {e.Ends.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture)}.");
            Log.Info($"Live world: community event '{e.Title}' began.");
            if (e.BossNear is { } near && Live.PlaceNamed(near) is { } place)
                StartBoss(new Placement(place.Cell, place.X, place.Y, place.Z, 0));
        }
        foreach (var title in _communityStarted.Where(t => active.All(e => e.Title != t)).ToList())
        {
            _communityStarted.Remove(title);
            if (_communityEnded.Add(title)) { AnnounceToAll($"{title} has ended. Thank you for taking part!"); Log.Info($"Live world: community event '{title}' ended."); }
        }
    }

    private static string Bonuses(LiveWorld.CommunityEvent e)
    {
        var parts = new List<string>();
        if (e.Experience > 1) parts.Add($"{e.Experience:0.##}x experience from kills");
        if (e.Loot > 1) parts.Add($"{e.Loot}x loot from corpses");
        if (e.BossNear is { } near) parts.Add($"a boss walks near {near}");
        return parts.Count == 0 ? "a gathering" : string.Join(", ", parts);
    }

    /// <summary>On entering the world: the update in force and the community events on now.</summary>
    private void TellLive(Connection client)
    {
        if (Live.Updates.Count == 0) return;
        if (Live.Current(LiveWorld.Today) is { } update)
            client.Send(Script2002.Chat($"Kingsland update {update.Number}: {update.Title}. Type @update to see what is new.", 8));
        foreach (var e in Live.Active(LiveWorld.Now))
            client.Send(Script2002.Chat($"On now: {e.Title} ({Bonuses(e)}) until {e.Ends.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture)}.", 8));
        foreach (var plan in ArrivedObjectives().Where(o => Objectives.Of(o.Title).CompletedAt is null))
            client.Send(Script2002.Chat($"World objective: {plan.Title}, {Objectives.Of(plan.Title).Count} of {plan.Goal} {WorldEventsContent.Plural(plan.Kind)} defeated. Type @objectives.", 8));
    }

    private bool HandleLiveCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (command.Equals("@update", StringComparison.OrdinalIgnoreCase) || command.Equals("@updates", StringComparison.OrdinalIgnoreCase))
        {
            var today = LiveWorld.Today;
            if (Live.Current(today) is not { } update)
            {
                client.Send(Script2002.Chat(Live.Next(today) is { } first ? $"The first Kingsland update arrives on {first.Starts:d MMM yyyy}." : "This world has no content updates.", 8));
                return true;
            }
            SayLong(client, $"Kingsland update {update.Number}: {update.Title} (since {update.Starts.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}). {update.Notes}");
            var lines = new List<string>();
            if (update.Creatures.Count > 0)
                lines.Add("New creatures: " + string.Join("; ", update.Creatures.Select(c => $"{c.Count} {WorldEventsContent.Plural(c.Kind)} {c.Metres:0} m {c.Toward} of {c.Near}")) + ".");
            if (update.Dungeons.Count > 0)
                {
                    var restored = update.Dungeons.Count(d => d.Restored);
                    lines.Add("New dungeons: " + string.Join("; ", update.Dungeons.Where(d => !d.Restored).Select(d => $"{d.Name}, through its portal in the portal halls")) +
                              (restored > 0 ? $"; and {restored} more restored (@dungeons)" : "") + ".");
                }
            if (update.Quests.Count > 0) lines.Add("New quests: " + string.Join("; ", update.Quests.Select(q => $"{q.Title}, from {q.Giver}")) + ".");
            if (update.Equipment.Count > 0)
                lines.Add("New equipment: " + string.Join("; ", update.Equipment.Select(e =>
                    $"{(_world?.Population.ItemTemplates.TryGetValue(e.Item, out var item) == true ? item.Name : $"item 0x{e.Item:X8}")}" +
                    (e.Vendor is { } v ? $" at {v} ({e.Price} gold)" : "") + (e.LootKind is { } k ? $" from {WorldEventsContent.Plural(k)}" : ""))) + ".");
            if (update.Clears.Count > 0) lines.Add("The world changes: " + string.Join(" ", update.Clears.Select(c => c.Text.Length > 0 ? c.Text : $"the land around {c.Near} is cleared.")));
            var balance = _balance;
            var changes = new List<string>();
            if (balance.PlayerDamage != 1) changes.Add($"players' damage x{balance.PlayerDamage:0.##}");
            if (balance.CreatureDamage != 1) changes.Add($"creatures' damage x{balance.CreatureDamage:0.##}");
            if (balance.Experience != 1) changes.Add($"experience x{balance.Experience:0.##}");
            changes.AddRange(balance.Skills.Select(s => $"{s.Key} x{s.Value:0.##}"));
            if (changes.Count > 0) lines.Add("Balancing: " + string.Join(", ", changes) + ".");
            foreach (var line in lines) SayLong(client, line);
            if (Live.Next(today) is { } next) client.Send(Script2002.Chat($"The next update, {next.Title}, arrives on {next.Starts.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.", 8));
            return true;
        }
        if (command.Equals("@events", StringComparison.OrdinalIgnoreCase))
        {
            var now = LiveWorld.Now;
            var active = Live.Active(now).ToList();
            var upcoming = Live.Upcoming(now).Take(5).ToList();
            if (active.Count == 0 && upcoming.Count == 0) { client.Send(Script2002.Chat("No community events are planned.", 8)); return true; }
            foreach (var e in active)
                client.Send(Script2002.Chat($"On now: {e.Title} ({Bonuses(e)}), {Math.Max(1, (int)(e.Ends - now).TotalMinutes)} minute(s) left.", 8));
            foreach (var e in upcoming)
                client.Send(Script2002.Chat($"Coming: {e.Title}, {e.Starts.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture)} to {e.Ends.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture)} ({Bonuses(e)}).", 8));
            return true;
        }
        return false;
    }
}
