// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The 2002 game's quests that its data names but cannot tell, restored (0.4.75, your "create add restore update" of "Recover
/// compatible native 2002 quest-giver placements and quest scripts", "Culling/bounty quests" and "Delivery, escort and
/// multi-step story/epic quest progression and rewards").
/// <list type="bullet">
/// <item>68 of the installed quests (Rashan's Revenge, Lodrog the Forsaken, the Great Tree, the Obelisk Searches, the Three
/// Doctrines, the Sanguine Fang, …) have an id, a name and phases, but no journal text and no rules: those lived on Turbine's
/// servers. <c>content/retail-restored.json</c> gives each its task and Kingsland-written words, under the game's own quest id
/// (its Quest panel names them). Where the 2002 world still has the quest's own people and things, they serve: the Spectre of
/// Rashan Twoblades, Lodrog the Forsaken, Seskri the Sclavus Scholar, the Sachem Mimbu give; the Shrines of the Root, Limb and
/// Leaf, the Ruby, Sapphire and Emerald Obelisks of three regions, the Kingdom Stones are where errands lead. Otherwise the
/// townsperson nearest the quest's creatures gives it.</item>
/// <item>Many-step stories: a family's first quest is its story (<see cref="QuestGoal.Story"/>); once it is taken, its parts are
/// offered, and it is done when all are handed in (each counted once). Its hand-in gives the story's reward.</item>
/// <item>Errands (<c>"type": "visit"</c>): the giver hands over something bound to carry to a place's stone, shrine or obelisk;
/// double-clicking it there finishes the errand, and an obelisk then gives the way to the next. Escorts walk with you (<c>"escort"</c>).
/// A dungeon's warden is hunted as itself (<c>"warden"</c>, <c>"dungeon"</c>: the Hovel's Filth King for Kill the Filthking).
/// A dungeon's own errand (<c>"library"</c>: the Old Cragstone Excavation) is given as a warden quest is, and done by bringing back
/// its <c>"item"</c>; what happens on the way is CragstoneExcavation.cs.</item>
/// <item>Culling: in each starting town, its keeper of bounties asks for the commonest creatures of each level band around it,
/// again every few hours (humanoids' heads are paid for besides: <c>@bounty</c>).</item>
/// </list>
/// </summary>
internal sealed partial class GameServer
{
    private const uint RestoredQuestBase = 0x4E000000, CullingQuestBase = 0x4E800000;
    /// <summary>
    /// The wiki's quests (content/wiki-quests.json, 2 December 2026): the same families and rows as retail-restored.json, ids of their own. Not 0x4D...: that prefix marks the
    /// couriers' parcels (CourierGameplay.cs, ItemUseGameplay.cs), and a quest item of these quests must not be told it is one.
    /// </summary>
    private const uint WikiQuestBase = 0x4B800000;

    private sealed record RestoredPlan(int Family, int Index, string Key, string Class, string Title, string Text, string Type, string[] Kinds,
        uint Goal, string Item, double Chance, string Giver, string Receiver, string Parcel, string After, bool AfterDone, uint Level,
        uint XpPercent, uint RepeatMinutes, bool Once, string Reward, string RewardName, string RewardText, int RewardXpBonus, float Metres,
        string Dungeon, uint FixedXp, string[] RewardGlyphs, uint ItemEntity = 0, string RewardConsumable = "", bool StandIn = false);

    /// <summary>How near a walk-in dungeon's place on the map a townsperson must live to give its warden quest (else one near its portal).</summary>
    private const float WardenGiverMetres = 2000;

    /// <summary>
    /// Once, after the game's own quests and the couriers: the restored quests and the culling hunts (retail-restored.json), then, by the same rules and
    /// with ids of their own, the wiki's quests (wiki-quests.json: the 2002 game's quests the old guides describe, in Kingsland's words).
    /// </summary>
    private void ApplyRestoredQuests(string file = "retail-restored.json", uint baseId = RestoredQuestBase)
    {
        if (_world is null) return;
        var path = Path.Combine(AppContext.BaseDirectory, "content", file);
        if (!File.Exists(path)) { if (baseId == RestoredQuestBase) Log.Info($"Restored quests: no content/{file}."); return; }
        JsonDocument document;
        try { document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (Exception ex) when (ex is JsonException or IOException) { Log.Warn($"Restored quests: content/{file} could not be read ({ex.Message})."); return; }
        using var _ = document;
        var population = _world.Population;
        var root = document.RootElement;
        static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static double D(JsonElement e, string name, double fallback) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
        static bool B(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        static string[] L(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : [];

        // Who may give: people (as the game's own quests choose them), the town's first; and things by name for errands. Not a
        // trader (a double-click would give quests, not open the shop: Amekin's lesson, 0.4.70), and not one of several who share
        // an identity ("Human Weapon Vendor" stands in many places: every one of them would offer the quest).
        var shared = population.Actors.Values.Where(a => a.IsNpc).GroupBy(WorldPopulation.NpcIdentity).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var people = population.Actors.Values.Where(a => IsPerson(a) && NamedLikeAPerson(a) && !_armsmongers.Contains(a.Id) &&
                                                         a.StoreOffers.Count == 0 && !shared.Contains(WorldPopulation.NpcIdentity(a))).ToList();
        var townsfolk = people.Where(a => TownOf(a.At).Length > 0).ToList();
        WorldActor? Named(string name)
        {
            if (name.Length == 0) return null;
            if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(name[2..], System.Globalization.NumberStyles.HexNumber, null, out var entity))
                return population.Actors.Values.Where(a => a.IsNpc && WorldPopulation.NpcIdentity(a) == entity).MinBy(a => a.Id);
            return population.Actors.Values.Where(a => a.IsNpc && NpcPopulation.Plain(a.Name).Equals(name, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Id);
        }
        // The townsperson nearest a spot who gives nothing yet (so the work spreads), else the nearest at all.
        WorldActor? NearestFree(Placement at)
        {
            var pool = townsfolk.Count > 0 ? townsfolk : people;
            return pool.Where(p => !_huntGivers.Contains(WorldPopulation.NpcIdentity(p))).MinBy(p => Finite(WorldPopulation.Distance(p.At, at)))
                   ?? pool.MinBy(p => Finite(WorldPopulation.Distance(p.At, at)));
        }
        static float Finite(float d) => float.IsFinite(d) ? d : float.MaxValue;
        WorldActor[] KindOf(string[] kinds) => population.Actors.Values
            .Where(a => a.IsCreature && !a.Temporary && kinds.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        // An errand's level: the creatures about its place (within 300 m), less a few, as a hunt's is its creatures' less two.
        var creatures = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary).ToList();
        uint NearLevel(Placement at) => creatures.Where(a => WorldPopulation.Distance(a.SpawnAt, at) is var d && float.IsFinite(d) && d <= 300)
            .Select(a => (int)a.Level).OrderBy(l => l).ToList() is { Count: > 0 } levels ? (uint)Math.Max(1, levels[levels.Count / 2] - 4) : 1u;

        int restored = 0, written = 0, stories = 0, errands = 0, escorts = 0; var skipped = new List<string>();
        var native = population.RetailQuests.ToDictionary(q => q.Class, q => q.Id, StringComparer.Ordinal);
        var families = root.TryGetProperty("families", out var f) ? f.EnumerateArray().ToArray() : [];
        for (var fi = 0; fi < families.Length; fi++)
        {
            var family = families[fi];
            var familyName = S(family, "family");
            WorldActor? familyGiver = Named(S(family, "giver"));
            if (S(family, "giver").Length > 0 && familyGiver is null) Log.Warn($"Restored quests: {familyName}'s giver '{S(family, "giver")}' is not placed; the townsperson nearest its creatures gives it.");
            // "alsoGiver": a second person or monument who gives the family's own rows too (the game's Obelisk Ancestor Heads give the Obelisk Searches that the Explorers give): the same quest
            // ids under a second giver, so what one has given the other takes in, and either takes the finished story.
            var alsoName = S(family, "alsoGiver");
            WorldActor? also = Named(alsoName);
            if (alsoName.Length > 0 && also is null) Log.Warn($"Restored quests: {familyName}'s second giver '{alsoName}' is not placed; only {S(family, "giver")} gives it.");
            var rows = family.TryGetProperty("quests", out var q) ? q.EnumerateArray().ToArray() : [];
            var plans = rows.Select((row, qi) => new RestoredPlan(fi, qi, S(row, "key"), S(row, "quest"), S(row, "title"), S(row, "text"),
                    S(row, "type") is { Length: > 0 } type ? type.ToLowerInvariant() : "kill", L(row, "kinds"), (uint)Math.Clamp(D(row, "goal", 1), 1, 100),
                    S(row, "item"), Math.Clamp(D(row, "chance", 0.5), 0.01, 1), S(row, "giver"), S(row, "receiver"), S(row, "parcel"), S(row, "after"),
                    B(row, "afterDone"), (uint)Math.Clamp(D(row, "level", 0), 0, 60), (uint)Math.Clamp(D(row, "xpPercent", 40), 1, 500),
                    (uint)Math.Clamp(D(row, "repeatMinutes", 0), 0, 7 * 24 * 60), B(row, "once"), S(row, "reward"), S(row, "rewardName"),
                    S(row, "rewardText"), (int)Math.Clamp(D(row, "rewardXpBonus", 0), 0, 10), (float)Math.Clamp(D(row, "metres", 8), 3, 60), S(row, "dungeon"),
                    (uint)Math.Clamp(D(row, "xp", 0), 0, uint.MaxValue), L(row, "rewardGlyphs"),
                    S(row, "itemEntity") is { Length: > 0 } itemEntity ? WorldPopulation.Hex(itemEntity) : 0u, S(row, "rewardConsumable"), B(row, "standIn")))
                .ToList();
            string KeyOf(RestoredPlan p) => p.Key.Length > 0 ? p.Key : p.Class.Length > 0 ? p.Class : p.Title;
            // A family's "slot" (content/wiki-quests.json: kept by tools/WikiQuests) fixes the ids of its quests for good, so a family added or reordered later never moves another's;
            // without one, the family's place in the file.
            var slot = family.TryGetProperty("slot", out var slotValue) && slotValue.ValueKind == JsonValueKind.Number && slotValue.TryGetInt32(out var fixedSlot) ? fixedSlot : fi;
            uint IdOf(RestoredPlan p) => p.Class.Length > 0 && native.TryGetValue(p.Class, out var id) ? id : baseId | ((uint)slot << 8) | (uint)p.Index;

            // First what each needs from the world: its creatures, its place, its giver, its level.
            var resolved = new Dictionary<int, (WorldActor Giver, uint[] Targets, WorldActor? Receiver, uint Level)>();
            var wardenOf = new Dictionary<int, string>();
            foreach (var plan in plans.Where(p => p.Type is "warden" or "library"))
            {
                // A dungeon's warden (the Hovel's Filth King): matched by the warden it is, not by its body's entity, which a
                // captured kind restored on its kin's body shares with every one of that kin.
                if (population.DungeonList.FirstOrDefault(x => x.Name.Equals(plan.Dungeon, StringComparison.OrdinalIgnoreCase)) is not { } dungeon)
                { skipped.Add($"{plan.Title} (no dungeon '{plan.Dungeon}')"); continue; }
                // Its giver lives nearest its place on the map (a walk-in cave's), else nearest its portal in the halls.
                var surface = new Placement(OutdoorGrid.CellAt(dungeon.Landblock, dungeon.Inside.X, dungeon.Inside.Y),
                    Math.Clamp(dungeon.Inside.X, 0, 160), Math.Clamp(dungeon.Inside.Y, 0, 160), dungeon.Inside.Z, 0);
                var near = NearestFree(surface);
                if ((near is null || WorldPopulation.Distance(near.At, surface) > WardenGiverMetres) && dungeon.Entrances.Count > 0)
                    near = NearestFree(dungeon.Entrances[0].Portal.At);
                familyGiver ??= near;
                var giver = Named(plan.Giver) ?? familyGiver;
                if (giver is null) { skipped.Add($"{plan.Title} (no giver)"); continue; }
                resolved[plan.Index] = (giver, [], null, plan.Level > 0 ? plan.Level : Math.Max(1, dungeon.TypicalLevel));
                wardenOf[plan.Index] = dungeon.Name;
            }
            foreach (var original in plans.Where(p => p.Type is not ("story" or "warden" or "library")).ToArray())
            {
                var plan = original;
                var kin = KindOf(plan.Kinds);
                // A hunt whose creatures the 2002 data does not have (the wiki's later lands: swarms, takeru, golems) with "standIn": a kind of similar level near its giver stands in,
                // and the quest says so (the same rule as NpcLifeGameplay's, which does it for the game's own quests).
                if (kin.Length == 0 && plan.StandIn && plan.Type is "kill" or "collect" && (Named(plan.Giver) ?? familyGiver) is { } standGiver && OutdoorGrid.IsOutdoor(standGiver.At.Cell) &&
                    StandInKind(creatures, Math.Max(1, plan.Level), standGiver.At, Math.Max(8, (int)plan.Goal)) is { } stand)
                {
                    var standKind = stand.Kind;
                    var plural = WorldEventsContent.Plural(standKind.Name);
                    var dx = stand.Near.X - standGiver.At.X + ((int)(stand.Near.Cell >> 24) - (int)(standGiver.At.Cell >> 24)) * OutdoorGrid.Block;
                    var dy = stand.Near.Y - standGiver.At.Y + ((int)((stand.Near.Cell >> 16) & 255) - (int)((standGiver.At.Cell >> 16) & 255)) * OutdoorGrid.Block;
                    plan = plan with
                    {
                        Title = $"{plan.Title} (in Kingsland: {plural})", Kinds = [standKind.Name],
                        Text = $"{plan.Text} The {string.Join(" and ", plan.Kinds)} of the old guides never came to this world, so {standGiver.Name} asks for {plan.Goal} {plural} instead " +
                               $"(level {standKind.Level}); the nearest are {WorldEventsContent.Roughly(dx, dy, "here")}."
                    };
                    kin = KindOf(plan.Kinds);
                    plans[plan.Index] = plan;
                }
                var receiver = plan.Type is "visit" or "escort" ? Named(plan.Receiver) : null;
                if (plan.Type is "kill" or "collect" && kin.Length == 0) { skipped.Add($"{plan.Title} (no {string.Join("/", plan.Kinds)} in this world)"); continue; }
                if (plan.Type is "visit" or "escort" && receiver is null) { skipped.Add($"{plan.Title} ({plan.Receiver} is not placed)"); continue; }
                var placed = kin.Where(a => !a.Generated).ToArray() is { Length: > 0 } recorded ? recorded : kin;
                var centre = placed.Length > 0 ? placed.OrderBy(a => a.Level).ElementAt(placed.Length / 2).At : receiver!.At;
                // A family without a named giver is given whole by the townsperson nearest its first part's creatures or place.
                familyGiver ??= NearestFree(centre);
                var giver = Named(plan.Giver) ?? familyGiver;
                if (giver is null) { skipped.Add($"{plan.Title} (no giver)"); continue; }
                if (receiver is not null && WorldPopulation.NpcIdentity(receiver) == WorldPopulation.NpcIdentity(giver)) { skipped.Add($"{plan.Title} (its giver is its place)"); continue; }
                var level = plan.Level > 0 ? plan.Level
                    : kin.Length > 0 ? (uint)Math.Max(1, kin.Select(a => (int)a.Level).OrderBy(l => l).ElementAt(kin.Length / 2) - 2) : NearLevel(receiver!.At);
                resolved[plan.Index] = (giver, kin.Select(a => a.Entity).Distinct().ToArray(), receiver, level);
            }
            // A story: given by the family's giver (else the giver of its first part), done when its parts are.
            foreach (var plan in plans.Where(p => p.Type == "story"))
            {
                var parts = plans.Where(p => p.Type != "story" && resolved.ContainsKey(p.Index)).ToList();
                if (parts.Count == 0) { skipped.Add($"{plan.Title} (none of its parts can be played)"); continue; }
                var giver = Named(plan.Giver) ?? familyGiver ?? resolved[parts[0].Index].Giver;
                resolved[plan.Index] = (giver, [], null, plan.Level > 0 ? plan.Level : parts.Min(p => resolved[p.Index].Level));
            }
            // Then the quests, in the family's order (the story first, so a giver offers it first).
            var ids = plans.Where(p => resolved.ContainsKey(p.Index)).ToDictionary(KeyOf, IdOf, StringComparer.OrdinalIgnoreCase);
            foreach (var plan in plans.Where(p => resolved.ContainsKey(p.Index)))
            {
                var (giver, targets, receiver, level) = resolved[plan.Index];
                var id = IdOf(plan);
                if (population.HuntQuests.Any(h => h.Id == id)) { skipped.Add($"{plan.Title} (its id is in use)"); continue; }
                uint after = 0;
                if (plan.After.Length > 0 && !ids.TryGetValue(plan.After, out after))
                { skipped.Add($"{plan.Title} (comes after '{plan.After}', which cannot be played)"); continue; }
                var reward = plan.Reward.Length == 0 ? null
                    : plan.Reward.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(plan.Reward[2..], System.Globalization.NumberStyles.HexNumber, null, out var definition)
                        ? population.ItemTemplates.GetValueOrDefault(definition)
                        : population.ItemTemplates.Values.FirstOrDefault(t => t.Name.Equals(plan.Reward, StringComparison.OrdinalIgnoreCase));
                if (plan.Reward.Length > 0 && reward is null) Log.Warn($"Restored quests: '{plan.Title}' rewards '{plan.Reward}', which this game's data lacks: experience only.");
                var rewardGlyphs = population.Glyphs.Template is null ? [] : plan.RewardGlyphs.Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(population.Glyphs.ByGlyph).OfType<VaultGlyphs.Vault>().Where(v => v.Entrance is not null).ToArray();
                if (rewardGlyphs.Length != plan.RewardGlyphs.Length) Log.Warn($"Restored quests: '{plan.Title}' has an unavailable reward glyph.");
                var kind = plan.Type switch
                {
                    "collect" => QuestGoal.Collect, "visit" => QuestGoal.Delivery, "escort" => QuestGoal.Escort, "story" => QuestGoal.Story,
                    "warden" => QuestGoal.Warden, "library" => QuestGoal.Collect, _ => QuestGoal.Kill
                };
                var parts = kind == QuestGoal.Story ? plans.Where(p => p.Type != "story" && resolved.ContainsKey(p.Index)).Select(IdOf).ToArray() : [];
                Placement? destination = null;
                if (kind == QuestGoal.Escort && receiver is not null) destination = population.Surfaces.NearestGround(receiver.At) ?? receiver.At;
                var goal = kind switch { QuestGoal.Story => (uint)parts.Length, QuestGoal.Kill or QuestGoal.Collect => plan.Goal, _ => 1u };
                var item = kind == QuestGoal.Delivery ? (plan.Parcel.Length > 0 ? plan.Parcel : $"Token for the {receiver!.Name}") : plan.Item;
                if (kind == QuestGoal.Collect && item.Length == 0) item = $"{plan.Title} Token";
                var added = new HuntQuest(id, WorldPopulation.NpcIdentity(giver), plan.Title, plan.Text, goal, level, after, 0,
                    plan.RepeatMinutes * 60, plan.FixedXp > 0 ? 0 : plan.XpPercent * 100, plan.FixedXp > 0 ? plan.FixedXp : 1_000_000,
                    targets, kind, item, plan.Chance, wardenOf.GetValueOrDefault(plan.Index, ""), reward?.Entity ?? 0,
                    RewardName: reward is not null ? plan.RewardName : "", RewardText: plan.RewardText, RewardXpBonus: plan.RewardXpBonus,
                    Once: plan.Once || (kind == QuestGoal.Delivery && plan.RepeatMinutes == 0), Receiver: receiver is not null && kind == QuestGoal.Delivery ? WorldPopulation.NpcIdentity(receiver) : 0,
                    ReceiverName: receiver?.Name ?? "", RequireCompleted: plan.AfterDone)
                    { Parts = parts, Destination = destination, DestinationName = receiver is not null ? $"the {receiver.Name}" : "", Radius = plan.Metres, RewardGlyphs = rewardGlyphs,
                        ItemEntity = plan.ItemEntity, RewardConsumable = plan.RewardConsumable };
                population.HuntQuests.Add(added);
                if (also is not null && plan.Giver.Length == 0 && WorldPopulation.NpcIdentity(also) != WorldPopulation.NpcIdentity(giver))
                    population.HuntQuests.Add(added with { Npc = WorldPopulation.NpcIdentity(also) });
                if (NamedLikeAPerson(giver))
                {
                    _huntGivers.Add(WorldPopulation.NpcIdentity(giver));
                    if (giver.RebuiltNpc && giver.StoreOffers.Count == 0) giver.Description = "Has work for adventurers. Double-click to ask about it.";
                }
                if (native.ContainsValue(id)) restored++; else written++;
                if (kind == QuestGoal.Story) stories++;
                if (kind == QuestGoal.Delivery) errands++;
                if (kind == QuestGoal.Escort) escorts++;
            }
        }
        if (baseId != RestoredQuestBase)
        {
            Log.Info($"Wiki quests (content/{file}): {written} quests set ({stories} stories, {errands} errands, {escorts} escorts)" +
                     (skipped.Count > 0 ? $"; left out: {string.Join(", ", skipped.Take(12))}{(skipped.Count > 12 ? $" and {skipped.Count - 12} more" : "")}." : "."));
            return;
        }
        var culls = root.TryGetProperty("culling", out var culling) ? AddCullingQuests(culling, people) : 0;
        var unruled = population.RetailQuests.Where(r => r.Kind == RetailQuestKind.Unknown && !population.HuntQuests.Any(h => h.Id == r.Id)).ToList();
        var missing = $"{unruled.Count}{(unruled.Count > 0 ? $" ({string.Join(", ", unruled.Select(r => $"{r.Name} {r.Id} {r.Class}"))})" : "")}";
        Log.Info($"Restored quests: {restored} of the game's own quests without journal text given Kingsland's words and tasks under their own ids, " +
                 $"{written} more parts of them ({stories} stories, {errands} errands to the 2002 world's own stones, shrines and obelisks, {escorts} escorts); " +
                 $"{culls} culling hunts; {missing} of the game's quests still without rules" +
                 (skipped.Count > 0 ? $"; left out: {string.Join(", ", skipped.Take(8))}{(skipped.Count > 8 ? $" and {skipped.Count - 8} more" : "")}." : "."));
    }

    /// <summary>
    /// The kind that stands in for creatures the 2002 data lacks (a wiki hunt with "standIn"): of the kinds placed outdoors, by name, at least <paramref name="common"/> of them (a
    /// unique or a boss cannot stand in for twenty), not a dungeon's "Elder" warden, one within five levels of the hunt's, the one with a placement nearest the giver; when none is that
    /// close in level, the closest in level, again nearest the giver. Returns a creature of the kind and its placement nearest the giver.
    /// </summary>
    private static (WorldActor Kind, Placement Near)? StandInKind(List<WorldActor> creatures, uint level, Placement giver, int common)
    {
        static float Far(float d) => float.IsFinite(d) ? d : float.MaxValue;
        var kinds = creatures.Where(a => OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) && !a.Name.StartsWith("Elder ", StringComparison.Ordinal)).GroupBy(a => a.Name)
            .Where(g => g.Count() >= common)
            .Select(g => { var near = g.MinBy(a => Far(WorldPopulation.Distance(giver, a.SpawnAt)))!; return (Kind: g.First(), Gap: Math.Abs((long)g.First().Level - level), Near: near.SpawnAt, Distance: Far(WorldPopulation.Distance(giver, near.SpawnAt))); })
            .ToList();
        if (kinds.Count == 0) return null;
        var close = kinds.Where(k => k.Gap <= 5).ToList();
        var pick = close.Count > 0 ? close.OrderBy(k => k.Distance).ThenBy(k => k.Kind.Name, StringComparer.Ordinal).First()
                                   : kinds.OrderBy(k => k.Gap).ThenBy(k => k.Distance).ThenBy(k => k.Kind.Name, StringComparer.Ordinal).First();
        return (pick.Kind, pick.Near);
    }

    /// <summary>
    /// Culling: around each starting town, the commonest creature of each level band, hunted again every few hours for its
    /// keeper of bounties (the townsperson nearest the town's heart who gives nothing else yet).
    /// </summary>
    private int AddCullingQuests(JsonElement culling, List<WorldActor> people)
    {
        var population = _world!.Population;
        var places = culling.TryGetProperty("places", out var p) ? p.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
        var metres = culling.TryGetProperty("metres", out var m) ? (float)m.GetDouble() : 2000;
        var goal = culling.TryGetProperty("goal", out var g) ? (uint)g.GetInt32() : 15;
        var repeat = culling.TryGetProperty("repeatMinutes", out var r) ? (uint)r.GetInt32() : 240;
        var xp = culling.TryGetProperty("xpPercent", out var x) ? (uint)x.GetInt32() : 50;
        (int Low, int High)[] bands = [(1, 8), (8, 16), (16, 26), (26, 40), (40, 61)];
        var count = 0;
        for (var pi = 0; pi < places.Length; pi++)
        {
            if (Live.PlaceNamed(places[pi]) is not { } place) { Log.Warn($"Restored quests: culling around '{places[pi]}', which is not one of the named places."); continue; }
            var at = new Placement(place.Cell, place.X, place.Y, place.Z, 0);
            // The nearest who gives nothing yet, within 600 m; else whoever is nearest (one more quest to their name).
            var near = people.Where(a => WorldPopulation.Distance(a.At, at) is var d && float.IsFinite(d) && d <= 600).ToList();
            var keeper = near.Where(a => !_huntGivers.Contains(WorldPopulation.NpcIdentity(a))).MinBy(a => WorldPopulation.Distance(a.At, at))
                         ?? near.MinBy(a => WorldPopulation.Distance(a.At, at));
            if (keeper is null) { Log.Warn($"Restored quests: no free townsperson near {place.Name} to keep its bounties."); continue; }
            var around = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) &&
                                                             WorldPopulation.Distance(at, a.SpawnAt) is var d && float.IsFinite(d) && d <= metres).ToList();
            for (var bi = 0; bi < bands.Length; bi++)
            {
                var (low, high) = bands[bi];
                // The two commonest kinds of the band (at least 4 placed).
                foreach (var (kind, ki) in around.Where(a => a.Level >= low && a.Level < high).GroupBy(a => a.Name).Where(k => k.Count() >= 4)
                             .OrderByDescending(k => k.Count()).Take(2).Select((k, i) => (k, i)))
                {
                var id = CullingQuestBase | ((uint)pi << 8) | (uint)(bi * 2 + ki);
                if (population.HuntQuests.Any(h => h.Id == id)) continue;
                var nearest = kind.MinBy(a => WorldPopulation.Distance(at, a.SpawnAt))!;
                var dx = nearest.SpawnAt.X - at.X + ((int)(nearest.SpawnAt.Cell >> 24) - (int)(at.Cell >> 24)) * OutdoorGrid.Block;
                var dy = nearest.SpawnAt.Y - at.Y + ((int)((nearest.SpawnAt.Cell >> 16) & 255) - (int)((at.Cell >> 16) & 255)) * OutdoorGrid.Block;
                var plural = WorldEventsContent.Plural(kind.Key);
                var level = (uint)Math.Max(1, kind.Select(a => (int)a.Level).OrderBy(l => l).ElementAt(kind.Count() / 2) - 2);
                population.HuntQuests.Add(new HuntQuest(id, WorldPopulation.NpcIdentity(keeper), $"Culling: {plural}",
                    $"{keeper.Name} keeps the bounties of {place.Name}: the {plural} press too near. Cull {goal} of them; the nearest are " +
                    $"{WorldEventsContent.Roughly(dx, dy, place.Name)}. The bounty is paid again every {repeat / 60} hours (and humanoids' heads besides: @bounty).",
                    goal, level, 0, 0, repeat * 60, xp * 100, 1_000_000, kind.Select(a => a.Entity).Distinct().ToArray()));
                count++;
                }
            }
            _huntGivers.Add(WorldPopulation.NpcIdentity(keeper));
            _cullingKeepers.Add((place.Name, keeper));
            if (keeper.RebuiltNpc && keeper.StoreOffers.Count == 0) keeper.Description = "Keeps the town's bounties. Double-click to ask about them.";
        }
        return count;
    }

    /// <summary>Each starting town's keeper of bounties (for <c>@culling</c>).</summary>
    private readonly List<(string Town, WorldActor Keeper)> _cullingKeepers = new();

    /// <summary><c>@culling</c>: each town's keeper of bounties and the creatures each asks for; <c>@stories</c>: the stories and who tells them.</summary>
    private bool HandleRestoredQuestCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (_world is null || client.Playing is not { } who) return false;
        if (command.Equals("@culling", StringComparison.OrdinalIgnoreCase))
        {
            if (_cullingKeepers.Count == 0) { client.Send(Script2002.Chat("No town keeps bounties in this world.", 8)); return true; }
            foreach (var (town, keeper) in _cullingKeepers)
            {
                var hunts = _world.Population.HuntQuests.Where(q => q.Id >> 20 == CullingQuestBase >> 20 && q.Npc == WorldPopulation.NpcIdentity(keeper))
                    .Select(q => $"{q.Title[9..]} (level {q.Level})");
                client.Send(Script2002.Chat($"Culling around {town}: {keeper.Name} pays for {string.Join(", ", hunts)}. Double-click {keeper.Name} to take them.", 8));
            }
            return true;
        }
        if (command.Equals("@stories", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTimeOffset.UtcNow;
            var stories = _world.Population.HuntQuests.Where(q => q.Kind == QuestGoal.Story).OrderBy(q => q.Level).ToList();
            client.Send(Script2002.Chat($"Stories of the 2002 game, restored: {stories.Count}. Take one from its teller, then its parts:", 8));
            foreach (var story in stories)
            {
                var teller = _world.Population.Actors.Values.FirstOrDefault(a => a.IsNpc && WorldPopulation.NpcIdentity(a) == story.Npc);
                var state = who.HuntCompletions.ContainsKey(story.Id) ? "done" : who.ActiveHunts.TryGetValue(story.Id, out var on)
                    ? $"{Progress(who, story, on)}/{story.Goal} parts" : WhyNot(who, story, now) is null ? "open" : $"level {story.Level}";
                client.Send(Script2002.Chat($"{story.Title}: {teller?.Name ?? "someone"}{(teller is not null && TownOf(teller.At) is { Length: > 0 } town ? $" in {town}" : "")}, {story.Goal} parts ({state}).", 8));
            }
            return true;
        }
        return false;
    }

    /// <summary>A quest handed in: each story it belongs to that the character is on moves on (and says so).</summary>
    private void StoryPartDone(Connection client, SavedCharacter character, HuntQuest part)
    {
        if (_world is null) return;
        foreach (var story in _world.Population.HuntQuests.Where(q => q.Kind == QuestGoal.Story && q.Parts.Contains(part.Id) && character.ActiveHunts.ContainsKey(q.Id)).DistinctBy(q => q.Id))
        {
            var done = Progress(character, story, character.ActiveHunts[story.Id]);
            UpdateJournal(client, story);
            client.Send(Script2002.Chat(done >= story.Goal
                ? $"{story.Title}: every part is done. Return to the one who set you on it."
                : $"{story.Title}: {done}/{story.Goal} parts done.", 8));
        }
    }
}
