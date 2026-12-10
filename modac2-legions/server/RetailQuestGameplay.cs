// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Asheron's Call 2's own quests made playable (0.4.34; your "add all Asheron's Call 2's Fallen Kings quests"). The installed
/// data holds each quest's id, name and journal (<see cref="RetailQuests"/>); the rules that ran them lived on Turbine's
/// servers, so Kingsland follows the journal: a hunt ("Kill 10 Sandy Armoredilloes.") counts kills of that kind; a boss ("Slay
/// the Sclavus Chosen in the Ariaki Vault.") is done when the warden of the dungeon that vault's way leads into falls (the
/// vault's own interior is not in this data); a shard ("Use the Ariaki Shard.") when the vault is opened with its glyph. Each
/// is offered by the person who lives nearest its creatures or its vault and gives none of Kingsland's own quests (the
/// original givers are not recorded), with the game's own name and journal text. Quests whose journal text this data lacks
/// cannot be followed and are not offered.
/// </summary>
internal sealed partial class GameServer
{
    private static readonly string[] NotAPerson = ["Stone", "Statue", "Obelisk", "Shrine", "Altar", "Idol", "Spirit", "Ancestor", "Totem", "Portal", "Pillar", "Pet"];

    /// <summary>No word of the name names a thing, a spirit or a pet ("Feral Pet Lasher").</summary>
    private static bool NamedLikeAPerson(WorldActor npc) =>
        !npc.Name.Split([' ', '-', ',', '\''], StringSplitOptions.RemoveEmptyEntries).Any(word => NotAPerson.Contains(word, StringComparer.OrdinalIgnoreCase));

    /// <summary>Once, when the world starts (after the NPCs are at work): the retail quests as quests people give.</summary>
    private void ApplyRetailQuests()
    {
        if (_world is null) return;
        var population = _world.Population;
        // Kingsland's own givers keep their work as it is; the game's quests go to the nearest of everyone else. (One person can
        // still have several, e.g. a vault's boss and its shard: each double-click gives the next.)
        // Only people living in a town give them (not a pet or a hermit out in the wild).
        var busy = _huntGivers.ToHashSet();
        // The armsmongers sell (HolyArmsGameplay.cs): a double-click opens their stock, never a quest.
        var anyone = population.Actors.Values.Where(a => IsPerson(a) && !busy.Contains(WorldPopulation.NpcIdentity(a)) && NamedLikeAPerson(a) &&
                                                         !_armsmongers.Contains(a.Id)).ToList();
        var townsfolk = anyone.Where(a => TownOf(a.At).Length > 0).ToList();
        var people = townsfolk.Count > 0 ? townsfolk : anyone;
        WorldActor? NearestPerson(Placement at) => people.MinBy(p => WorldPopulation.Distance(p.At, at));
        int hunts = 0, bosses = 0, shards = 0; var unplaced = new List<string>(); var standIns = new List<string>();
        foreach (var quest in population.RetailQuests.Where(q => q.Kind != RetailQuestKind.Unknown))
        {
            if (population.HuntQuests.Any(h => h.Id == quest.Id)) continue;
            // The first phase's journal as one line ("…stop their infestation.\n\nKill 10 Sandy Armoredilloes.\n").
            var text = System.Text.RegularExpressions.Regex.Replace(string.Join(" ", quest.Journal.Take(1)), @"\s+", " ").Trim();
            switch (quest.Kind)
            {
                case RetailQuestKind.Hunt:
                {
                    // Where the captures recorded the kind (Kingsland's camps and fills follow it, they do not move its giver).
                    var kind = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && !a.Generated && Matches(a.Name, quest.Target)).ToList();
                    // A kind the 2002 world does not place (Wasp Bane's green wasps, 0.5.3): the recorded kin sharing the target's last
                    // word, the gentlest of them, stands in, named in the title as the authored hunts' stand-ins are (NpcLifeGameplay).
                    var standIn = kind.Count == 0 && KinOf(quest.Target) is { Count: > 0 } kin ? kin : null;
                    if (standIn is not null) kind = standIn;
                    if (kind.Count == 0 || NearestPerson(kind[kind.Count / 2].At) is not { } giver) { unplaced.Add($"{quest.Name} ({quest.Target})"); continue; }
                    var level = (uint)Math.Max(1, kind.Select(a => (int)a.Level).OrderBy(l => l).ElementAt(kind.Count / 2) - 2);
                    var plural = WorldEventsContent.Plural(kind[0].Name);
                    population.HuntQuests.Add(new HuntQuest(quest.Id, WorldPopulation.NpcIdentity(giver), standIn is null ? quest.Name : $"{quest.Name} (in Kingsland: {plural})",
                        standIn is null ? text : $"{text} (The {quest.Target} this hunt was written for never came to this world: {plural} stand in for them.)",
                        quest.Goal, level, 0, 0, 3600, 6000, 1_000_000, kind.Select(a => a.Entity).Distinct().ToArray()));
                    if (standIn is not null) standIns.Add($"{quest.Name}: {plural} for {quest.Target}");
                    _huntGivers.Add(WorldPopulation.NpcIdentity(giver)); hunts++;
                    break;
                }
                case RetailQuestKind.Boss or RetailQuestKind.Shard:
                {
                    var vault = VaultFor(quest);
                    if (vault?.Dungeon is not { } dungeon || vault.Entrance is not { } entrance || NearestPerson(entrance.At) is not { } giver)
                    { unplaced.Add(quest.Name); continue; }
                    var level = Math.Max(1u, entrance.RequiredLevel);
                    var boss = quest.Kind == RetailQuestKind.Boss;
                    population.HuntQuests.Add(new HuntQuest(quest.Id, WorldPopulation.NpcIdentity(giver), quest.Name,
                        text + (boss ? $" (In Kingsland the way to {quest.Place switch { "" => "it", var p => p }} leads into {dungeon.Name}: its warden stands for them.)"
                                     : population.Shards.ForGlyph(vault.Glyph) is { } shard
                                         ? $" (In Kingsland: the {shard.Name} stands {shard.Where}; the vault's door opens for {VaultGlyphs.WithArticle(vault.Glyph)}.)"
                                         : $" (In Kingsland: open the vault's portal with {VaultGlyphs.WithArticle(vault.Glyph)}.)"),
                        1, level, 0, 0, boss ? 24 * 3600u : 3600u, boss ? 12000u : 4000u, 1_000_000, [],
                        boss ? QuestGoal.Warden : QuestGoal.Vault, Dungeon: boss ? dungeon.Name : vault.Glyph));
                    _huntGivers.Add(WorldPopulation.NpcIdentity(giver));
                    if (boss) bosses++; else shards++;
                    break;
                }
            }
        }
        Log.Info($"Retail quests in play: {hunts} hunts, {bosses} bosses and {shards} shards from the installed data, each offered by the townsperson " +
                 $"living nearest its creatures or vault; {population.RetailQuests.Count(q => q.Kind == RetailQuestKind.Unknown)} without journal text or a rule for it and " +
                 $"{unplaced.Count} whose creatures or vault this world lacks are not offered{(unplaced.Count > 0 ? $" ({string.Join(", ", unplaced.Take(6))})" : "")}" +
                 $"{(standIns.Count > 0 ? $"; {standIns.Count} hunt(s) with a stand-in kin ({string.Join("; ", standIns)})" : "")}.");
    }

    /// <summary>A creature's name matches a quest's target kind (its singular, ignoring case).</summary>
    /// <summary>
    /// The recorded creatures standing in for a kind the 2002 world does not place: those whose name holds the target's last word
    /// ("Green Wasps": the Phyntos Wasps), of the kind with the lowest middle level; none for a one-letter or missing word.
    /// </summary>
    private List<WorldActor> KinOf(string target)
    {
        var word = RetailQuests.Singular(target.Trim()).Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        if (word.Length < 3) return [];
        return _world!.Population.Actors.Values
            .Where(a => a.IsCreature && !a.Temporary && !a.Generated &&
                        a.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.Equals(word, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(a => a.Name).OrderBy(g => g.Select(a => a.Level).OrderBy(l => l).ElementAt(g.Count() / 2)).ThenByDescending(g => g.Count())
            .FirstOrDefault()?.ToList() ?? [];
    }

    private static bool Matches(string creature, string target) =>
        creature.Equals(target, StringComparison.OrdinalIgnoreCase) || RetailQuests.Singular(creature).Equals(target, StringComparison.OrdinalIgnoreCase);

    /// <summary>The vault a boss or shard quest names ("the Ariaki Vault", "Ariaki Shard"), by the first word that names one.</summary>
    private VaultGlyphs.Vault? VaultFor(RetailQuest quest)
    {
        var glyphs = _world!.Population.Glyphs;
        var words = $"{quest.Place} {quest.Target} {quest.Name} {RetailQuests.Readable(quest.Class)}"
            .Split([' ', '(', ')', '.', ','], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 3 && w is not ("Vault" or "Shard" or "Slay" or "Boss" or "Quest" or "Chosen" or "Keeper"));
        foreach (var word in words)
            if (glyphs.Find(word).FirstOrDefault() is { } vault) return vault;
        return null;
    }

    /// <summary>
    /// A vault opened with its glyph (OpenVault calls this). Where the vault keeps its story shard (VaultShards, 0.4.60) its shard
    /// quest waits for the shard's vision ("Use the Arwic Shard."); a vault without one finishes it here.
    /// </summary>
    private void RecordVaultOpened(Connection client, SavedCharacter character, string glyph)
    {
        if (_world?.Population.Shards.ForGlyph(glyph) is { } shard)
        {
            if (!character.ShardsSeen.Contains(shard.Name, StringComparer.OrdinalIgnoreCase))
                client.Send(Script2002.Chat($"The {shard.Name} waits {shard.Where}, to show a secret from Dereth's past.", 8));
            return;
        }
        FinishShardQuests(client, character, glyph, "the vault is open");
    }

    /// <summary>A vault's shard seen: that vault's shard quest is done (VaultShardGameplay calls this).</summary>
    private void RecordShardSeen(Connection client, SavedCharacter character, string glyph) =>
        FinishShardQuests(client, character, glyph, "you have seen the shard's vision");

    private void FinishShardQuests(Connection client, SavedCharacter character, string glyph, string done)
    {
        foreach (var (id, progress) in character.ActiveHunts.ToArray())
        {
            if (_world?.Population.HuntQuests.FirstOrDefault(q => q.Id == id) is not { Kind: QuestGoal.Vault } quest ||
                progress.Kills >= quest.Goal || !quest.Dungeon.Equals(glyph, StringComparison.OrdinalIgnoreCase)) continue;
            progress.Kills = quest.Goal;
            UpdateJournal(client, quest);
            client.Send(Script2002.Chat($"{quest.Title}: {done}. Return to the one who sent you.", 8));
            _characters.Save();
        }
    }
}
