// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text;

namespace MODAC2.Server;

/// <summary>
/// The quest audit (2 December 2026, your "code in, an AI duplicate of all quest coordinates; to do in person perspective, checking if all work; by
/// teleporting to all of them, and testing them if it starts and ends"): with <c>MODAC2_QUEST_AUDIT=file.tsv</c> the server writes, once the world is
/// built, one row for every quest it offers (the game's own, the couriers', the restored and the wiki ones): its id, title, kind and level, who gives it and
/// where that person stands (cell, metres, the map's north and east), where it is handed in, where its creatures are, and what is wrong with any of it.
/// The replay <c>quest-audit</c> (tests\GameplayReplay\QuestAuditScenario.cs) reads that file and goes to every giver and receiver as a player would.
/// </summary>
internal sealed partial class GameServer
{
    internal const string QuestAuditHeader = "id\ttitle\tjournalTitle\tkind\tlevel\tgoal\tprerequisite\tgiver\tgiverEntity\tgiverPlaced\tgiverCell\tgiverX\tgiverY\tgiverZ\tgiverNorth\tgiverEast\t" +
                                             "receiver\treceiverPlaced\treceiverNorth\treceiverEast\tdestination\tdungeon\ttargetKinds\ttargetPlaced\tnearestTargetMetres\tproblems";

    private void AuditQuests()
    {
        if (_world is null || Environment.GetEnvironmentVariable("MODAC2_QUEST_AUDIT") is not { Length: > 0 } path) return;
        var population = _world.Population;
        var people = population.Actors.Values.Where(a => a.IsNpc).ToLookup(a => WorldPopulation.NpcIdentity(a));
        var creatures = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary).ToLookup(a => a.Entity);
        var unresolved = population.SurfaceUnresolved.ToHashSet();
        var ids = population.HuntQuests.Select(q => q.Id).ToHashSet();
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder(QuestAuditHeader).Append('\n');
        var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var shortened = 0;
        foreach (var q in population.HuntQuests.OrderBy(q => q.Id))
        {
            var problems = new List<string>();
            // The title (a player reads it in the Quest window and in "Quest accepted: ..."): present, begins with a capital letter or a digit, no stray spaces.
            if (string.IsNullOrWhiteSpace(q.Title)) problems.Add("no title");
            else
            {
                if (!char.IsUpper(q.Title[0]) && !char.IsDigit(q.Title[0]) && q.Title[0] != '"' && q.Title[0] != '\'') problems.Add($"title begins with '{q.Title[0]}'");
                if (q.Title.Contains("  ", StringComparison.Ordinal) || q.Title != q.Title.Trim()) problems.Add("title has stray spaces");
                if (q.Title.Contains('\t') || q.Title.Contains('\n')) problems.Add("title has a control character");
                if (QuestTitles.Display(q.Title) != q.Title.Trim()) shortened++; // (not a problem: the Quest window's list cannot show it whole, QuestTitles.cs)
            }
            if (string.IsNullOrWhiteSpace(q.Text)) problems.Add("no story text");
            var givers = people[q.Npc].OrderBy(a => a.Id).ToList();
            var giver = givers.FirstOrDefault();
            if (giver is null) problems.Add("giver not placed");
            else if (givers.All(a => unresolved.Contains(a.Id))) problems.Add("giver has no verified standing surface");
            if (q.Prerequisite != 0 && !ids.Contains(q.Prerequisite)) problems.Add("prerequisite quest is not offered");
            var receivers = q.Receiver != 0 ? people[q.Receiver].OrderBy(a => a.Id).ToList() : [];
            var targetPlaced = 0; var nearest = float.NaN;
            switch (q.Kind)
            {
                case QuestGoal.Kill:
                    if (q.Targets.Length == 0) problems.Add("no creature kinds");
                    else
                    {
                        var placed = q.Targets.SelectMany(t => creatures[t]).ToList();
                        targetPlaced = placed.Count;
                        if (placed.Count == 0) problems.Add("no creature of its kinds is placed");
                        else if (giver is not null)
                        {
                            nearest = placed.Select(a => WorldPopulation.Distance(giver.At, a.At)).Where(float.IsFinite).DefaultIfEmpty(float.NaN).Min();
                            if (float.IsFinite(nearest) && nearest > 4000) problems.Add($"nearest creature is {nearest:0} m from the giver");
                        }
                    }
                    break;
                case QuestGoal.Collect:
                    if (string.IsNullOrWhiteSpace(q.Item)) problems.Add("no item to collect");
                    // Its item must be something this world can make (build 235: on the Legions world none could be, so none dropped).
                    if (!(q.ItemEntity != 0 && population.ItemTemplates.ContainsKey(q.ItemEntity)) && population.QuestToken is null)
                        problems.Add("its item cannot be made in this world");
                    if (q.Targets.Length == 0) problems.Add("no creature kinds");
                    else
                    {
                        var placed = q.Targets.SelectMany(t => creatures[t]).ToList();
                        targetPlaced = placed.Count;
                        if (placed.Count == 0) problems.Add("no creature of its kinds is placed");
                        else if (giver is not null)
                        {
                            nearest = placed.Select(a => WorldPopulation.Distance(giver.At, a.At)).Where(float.IsFinite).DefaultIfEmpty(float.NaN).Min();
                            if (float.IsFinite(nearest) && nearest > 4000) problems.Add($"nearest creature is {nearest:0} m from the giver");
                        }
                    }
                    break;
                case QuestGoal.Warden:
                    if (!population.DungeonList.Any(d => string.Equals(d.Name, q.Dungeon, StringComparison.OrdinalIgnoreCase))) problems.Add($"dungeon '{q.Dungeon}' is not in the world");
                    break;
                case QuestGoal.Vault:
                    if (string.IsNullOrWhiteSpace(q.Dungeon)) problems.Add("no vault named");
                    break;
                case QuestGoal.Delivery:
                    if (q.Receiver == 0) problems.Add("no receiver");
                    else if (receivers.Count == 0) problems.Add("receiver not placed");
                    else if (q.Receiver == q.Npc) problems.Add("receiver is the giver");
                    else if (receivers.All(a => unresolved.Contains(a.Id))) problems.Add("receiver has no verified standing surface");
                    if (string.IsNullOrWhiteSpace(q.Item)) problems.Add("no parcel named");
                    if (population.QuestToken is null) problems.Add("its parcel cannot be made in this world");
                    break;
                case QuestGoal.Escort:
                    if (q.Destination is null) problems.Add("no destination");
                    break;
                case QuestGoal.Story:
                    if (q.Parts.Length == 0) problems.Add("a story without parts");
                    else if (q.Parts.Any(p => !ids.Contains(p))) problems.Add("a part of the story is not offered");
                    break;
            }
            foreach (var p in problems)
            {
                var kind = p.Contains('\'') || p.Contains(" m from") ? p[..Math.Min(p.Length, 22)] : p; // (a name or a number in it: counted by its beginning)
                tally[kind] = tally.GetValueOrDefault(kind) + 1;
            }
            string Num(float v) => v.ToString("0.0", inv);
            var (gn, ge) = giver is null ? (float.NaN, float.NaN) : MapCoordinates(giver.At);
            var rec = receivers.FirstOrDefault();
            var (rn, re) = rec is null ? (float.NaN, float.NaN) : MapCoordinates(rec.At);
            text.Append(string.Join('\t', $"0x{q.Id:X8}", q.Title, QuestTitles.Display(q.Title), q.Kind, q.Level, q.Goal, q.Prerequisite == 0 ? "" : $"0x{q.Prerequisite:X8}",
                giver?.Name ?? "", $"0x{q.Npc:X8}", givers.Count, giver is null ? "" : $"0x{giver.At.Cell:X8}", giver is null ? "" : Num(giver.At.X), giver is null ? "" : Num(giver.At.Y),
                giver is null ? "" : Num(giver.At.Z), giver is null ? "" : Num(gn), giver is null ? "" : Num(ge),
                q.ReceiverName, receivers.Count, rec is null ? "" : Num(rn), rec is null ? "" : Num(re), q.DestinationName, q.Dungeon, q.Targets.Length, targetPlaced,
                float.IsFinite(nearest) ? Num(nearest) : "", string.Join("; ", problems))).Append('\n');
        }
        try
        {
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            var bad = text.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Count(l => !l.EndsWith('\t'));
            Log.Info($"Quest audit: {population.HuntQuests.Count} quests written to {path}; {bad} with something wrong; {shortened} titles shortened to fit the Quest window" + (tally.Count > 0 ? $" ({string.Join(", ", tally.Select(t => $"{t.Value} x {t.Key}"))})" : "") + ".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Quest audit could not be written: {ex.Message}"); }
    }
}
