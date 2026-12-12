using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed class SavedQuestJournal
{
    public uint Id { get; set; }
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public uint Status { get; set; } = 0x10000000;
    public uint Phase { get; set; } = 1;
    /// <summary>The level the quest is meant for: the Quest window's "Intended Level" (0 until build 244 for every quest).</summary>
    public uint Level { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset DoneAt { get; set; }
    public uint LimitSeconds { get; set; }
    public uint RepeatSeconds { get; set; }
}

internal static class QuestJournalWire
{
    // The Legions client's gmQuestInfo, found by sending variants to the real client (@qtest, 9 December 2026): id, name, DESCRIPTION, icon, status,
    // phase, journal entry, challenge LEVEL, bestowal and done times, expires, seconds remaining, seconds until retry, MAXED OUT. That is AC2RE's
    // layout without its last field (the play-FX flag): an entry with it, or with the 2002 layout, makes the client drop the whole message.
    internal static void Write(AC2Writer w, SavedQuestJournal q)
    {
        var now = DateTimeOffset.UtcNow;
        // The window's list cuts a title that is too wide from its left end ("stroy the Tanglefoot Vermin"): the title is brought within the room and, when it
        // had to be shortened, the full title leads the description (QuestTitles.cs).
        var shown = QuestTitles.Display(q.Title);
        // The text is "what to do now" and, after a blank line, the story: the first is the journal entry, the second the description.
        var split = q.Text.IndexOf("\n\n", StringComparison.Ordinal);
        var doing = split < 0 ? q.Text : q.Text[..split];
        var story = split < 0 ? "" : q.Text[(split + 2)..];
        if (shown != q.Title.Trim()) story = $"{q.Title.Trim()}\n\n{story}".TrimEnd();
        w.Write(q.Id); new StringInfo(shown).write(w); new StringInfo(story).write(w); w.Write(0x41003418u);
        // 6330 native UI compares status exactly (0x59DE50); phase has its own separate word.
        w.Write(q.Status & 0xF0000000u); w.Write(q.Phase); new StringInfo(doing).write(w);
        w.Write(q.Level); // challenge level: the Quest window's "Intended Level"
        w.Write(0d); w.Write(0d);
        w.Write(q.LimitSeconds > 0 ? 1u : 0u);
        w.Write(q.LimitSeconds > 0 ? Math.Max(0, q.LimitSeconds - (now - q.StartedAt).TotalSeconds) : 0d);
        w.Write(q.DoneAt != default && q.RepeatSeconds > 0 ? Math.Max(0, q.RepeatSeconds - (now - q.DoneAt).TotalSeconds) : 0d);
        w.Write(0u); // maxed out
    }

    /// <summary>EXPERIMENT (@qtest SPEC): one quest entry in a layout chosen by letters: d description after the name, l challenge level after the journal
    /// entry, m maxed-out and f play-fx flags at the end, t string-table tokens instead of literal text, r the reference server's values.</summary>
    internal static void WriteVariant(AC2Writer w, SavedQuestJournal q, string spec)
    {
        bool Has(char c) => spec.Contains(c);
        StringInfo Text(string literal, uint token) => Has('t') ? new StringInfo(new DataId(0x250017EB), new StringId(token)) : new StringInfo(literal);
        w.Write(q.Id); Text(q.Title, 0xA8607CEC).write(w); if (Has('d')) Text(q.Text, 0x6C459364).write(w); w.Write(Has('r') ? 0x4100034Bu : 0x41003418u);
        w.Write(q.Status & 0xF0000000u); w.Write(q.Phase); Text(q.Text, 0x2E5C1E52).write(w);
        if (Has('l')) w.Write(Has('r') ? unchecked((uint)-999) : 0u);
        w.Write(Has('r') ? 129500898.25912432 : 0d); w.Write(Has('r') ? -1355582621.7408757 : 0d);
        w.Write(Has('r') ? 1u : 0u);
        w.Write(Has('r') ? 10800d : 0d); w.Write(0d);
        if (Has('m')) w.Write(Has('r') ? 1u : 0u);
        if (Has('f')) w.Write(0u);
    }

    internal static RawMessage UpdateVariant(SavedQuestJournal q, string spec) => Script2002.Call(0x82130024, Script2002.Build(w =>
    {
        Script2002.Integer(w, 0);
        foreach (var word in new uint[] { 5, 1, 1, 0x44000100, 0, 0xFFFF00A0 }) w.Write(word);
        WriteVariant(w, q, spec); w.Write(0u); Script2002.Integer(w, 0x20000001);
    }));

    internal static void List(AC2Writer w, SavedCharacter character)
    {
        foreach (var word in new uint[] { 5, 1, 1, 0x44000100, 0, 0xFFFF00A1 }) w.Write(word);
        var shown = character.QuestJournal.Values.OrderBy(q => q.Id).ToArray();
        w.Write((uint)shown.Length);
        foreach (var q in shown) Write(w, q);
        w.Write(0u);
    }

    internal static RawMessage Update(SavedQuestJournal q, uint kind) => Script2002.Call(0x82130024, Script2002.Build(w =>
    {
        Script2002.Integer(w, 0);
        foreach (var word in new uint[] { 5, 1, 1, 0x44000100, 0, 0xFFFF00A0 }) w.Write(word);
        Write(w, q); w.Write(0u); Script2002.Integer(w, kind);
    }));
}

internal sealed partial class GameServer
{
    private float _nextQuestExpiry;

    private void UpdateJournal(Connection client, HuntQuest quest, uint kind = 0x20000001)
    {
        var c = client.Playing!;
        c.ActiveHunts.TryGetValue(quest.Id, out var active);
        var completed = kind == 0x30000000;
        var done = active is not null ? Progress(c, quest, active) : completed ? quest.Goal : 0;
        // Story phases are one-based. Phase 1 is the first step; completing a part
        // advances to the next phase, capped at the final phase. The previous
        // active/completed 1-or-2 mapping left every three-part story showing 2/3.
        var phase = quest.Kind == QuestGoal.Story
            ? Math.Min(quest.Goal, Math.Max(1u, done + 1))
            : done >= quest.Goal ? 2u : 1u;
        var giver = _world!.Population.Actors.Values.FirstOrDefault(quest.From);
        // What to do now comes first, the story after it (0.4.38, your "unclutter the journal").
        var who = giver is null ? "your quest giver" : $"{giver.Name}{(TownOf(giver.At) is { Length: > 0 } town ? $" in {town}" : "")}";
        var entry = new SavedQuestJournal { Id = quest.Id, Title = quest.Title,
            Text = $"{ObjectiveOf(c, quest, done)}. {(completed ? "Done." : done >= quest.Goal ? $"Return to {who}." : $"From {who}.")}\n\n{quest.Text}",
            Status = completed ? 0x30000000u : 0x10000000u, Phase = phase, Level = PlayerProgression.Reachable(quest.Level),
            StartedAt = active?.StartedAt ?? c.QuestJournal.GetValueOrDefault(quest.Id)?.StartedAt ?? DateTimeOffset.UtcNow,
            DoneAt = completed ? DateTimeOffset.UtcNow : default, LimitSeconds = active is not null ? quest.LimitSeconds : 0,
            RepeatSeconds = quest.RepeatSeconds };
        if (kind is 0x40000000 or 0x50000000) c.QuestJournal.Remove(quest.Id);
        else c.QuestJournal[quest.Id] = entry;
        client.Send(QuestJournalWire.Update(entry, kind));
    }

    /// <summary>
    /// Finished quests leave the journal (0.4.38, your "unclutter the journal"): one whose repeat time is still running stays,
    /// so the Quest window shows when it comes round again; every other finished one goes. Called before the journal is sent
    /// at login.
    /// </summary>
    internal static int PruneJournal(SavedCharacter character, DateTimeOffset now)
    {
        var gone = character.QuestJournal.Where(p => p.Value.Status == 0x30000000u &&
                (p.Value.RepeatSeconds == 0 || p.Value.DoneAt == default || now - p.Value.DoneAt >= TimeSpan.FromSeconds(p.Value.RepeatSeconds)))
            .Select(p => p.Key).ToList();
        foreach (var id in gone) character.QuestJournal.Remove(id);
        return gone.Count;
    }

    private void RestoreJournal(Connection client)
    {
        ExpireQuests(client, client.Playing!, DateTimeOffset.UtcNow);
        foreach (var id in client.Playing!.ActiveHunts.Keys.ToArray())
            if (_world?.Population.HuntQuests.FirstOrDefault(q => q.Id == id) is { } quest) UpdateJournal(client, quest);
        _characters.Save();
    }

    private void TellJournal(Connection client)
    {
        var c = client.Playing!;
        ExpireQuests(client, c, DateTimeOffset.UtcNow);
        client.Send(Script2002.Chat($"Quest journal: {c.ActiveHunts.Count} of {MaxActiveQuests} (the game's Quest window has the full text).", 8));
        foreach (var id in c.ActiveHunts.Keys)
        {
            if (_world?.Population.HuntQuests.FirstOrDefault(q => q.Id == id) is not { } q) continue;
            var giver = _world.Population.Actors.Values.Where(q.From)
                .MinBy(a => WorldPopulation.Distance(Position(c), a.At));
            var remaining = q.LimitSeconds > 0 ? $", {Math.Max(0, Math.Ceiling(q.LimitSeconds / 60d - (DateTimeOffset.UtcNow - c.ActiveHunts[id].StartedAt).TotalMinutes))} min left" : "";
            // One short line each: progress, time left, and who gave it (by town, not by cell and coordinates).
            client.Send(Script2002.Chat($"{q.Title}: {Objective(q, Progress(c, q, c.ActiveHunts[id]))}{remaining}" +
                (giver is null ? "." : $" ({giver.Name}{(TownOf(giver.At) is { Length: > 0 } town ? $", {town}" : "")})."), 8));
        }
    }
}
