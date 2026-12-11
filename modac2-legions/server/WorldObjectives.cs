// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's world objectives (0.4.52, the 1.0.00 list's "persistent world objectives"): goals the whole world works on
/// together, written in an update of <c>content/updates.json</c> ("objectives": defeat <c>goal</c> of <c>kind</c> across
/// Kingsland). Every kill by anyone counts; the count survives restarts (<c>world-objectives.json</c> beside the saved
/// characters). At a quarter, a half and three quarters everyone is told; when the goal falls, every kill earns
/// <c>experience</c> times the experience for <c>hours</c>, and after <c>repeatDays</c> (0: never) the objective starts again.
/// These are Kingsland's own: the 2002 game files hold no live objectives.
/// </summary>
internal sealed class WorldObjectiveStore
{
    internal sealed class State
    {
        public uint Count { get; set; }
        public int Round { get; set; } = 1;
        public DateTime? CompletedAt { get; set; }
        public DateTime? RewardUntil { get; set; }
        public string LastBlow { get; set; } = "";
    }

    private readonly string _path;
    private readonly Dictionary<string, State> _states;

    public WorldObjectiveStore(string path)
    {
        _path = path;
        _states = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, State>>(File.ReadAllText(path)) is { } saved)
                foreach (var (title, state) in saved) _states[title] = state;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Warn($"World objectives: {Path.GetFileName(path)} could not be read ({ex.Message}); they start again from nothing.");
        }
    }

    public State Of(string title) => _states.TryGetValue(title, out var state) ? state : _states[title] = new State();

    /// <summary>Writes the objectives through a temporary file, so a crash mid-write keeps the last good copy.</summary>
    public void Save()
    {
        try
        {
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_states, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (IOException ex) { Log.Warn($"World objectives could not be saved ({ex.Message}); they are kept in memory and saved at the next change."); }
    }
}

internal sealed partial class GameServer
{
    private WorldObjectiveStore? _objectives;
    private WorldObjectiveStore Objectives => _objectives ??= new WorldObjectiveStore(Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, "world-objectives.json"));

    /// <summary>The objectives of the updates that have arrived, oldest first.</summary>
    private IEnumerable<LiveWorld.ObjectivePlan> ArrivedObjectives() => Live.Arrived(LiveWorld.Today).SelectMany(u => u.Objectives);

    /// <summary>The experience factor of objectives whose reward is on now (1 when none), and the title of the best.</summary>
    private (float Factor, string? Title) ObjectiveExperience()
    {
        var now = LiveWorld.Now;
        var best = ArrivedObjectives().Where(o => Objectives.Of(o.Title).RewardUntil is { } until && now < until).MaxBy(o => o.Experience);
        return best is null ? (1, null) : (best.Experience, best.Title);
    }

    /// <summary>A kill counts toward every arrived objective for its kind that is not yet met; the milestones are told to everyone.</summary>
    private void RecordObjectiveKill(SavedCharacter killer, WorldActor creature)
    {
        var changed = false;
        foreach (var plan in ArrivedObjectives().Where(o => o.Kind.Equals(creature.Name, StringComparison.OrdinalIgnoreCase)))
        {
            var state = Objectives.Of(plan.Title);
            if (state.CompletedAt is not null) continue;
            AdvanceObjective(plan, state, 1, killer.Name);
            changed = true;
        }
        if (changed) Objectives.Save();
    }

    private void AdvanceObjective(LiveWorld.ObjectivePlan plan, WorldObjectiveStore.State state, uint by, string who)
    {
        var before = state.Count;
        state.Count = Math.Min(plan.Goal, state.Count + by);
        state.LastBlow = who;
        foreach (var quarter in new[] { 1, 2, 3 })
        {
            var mark = (uint)Math.Ceiling(plan.Goal * quarter / 4.0);
            if (before < mark && state.Count >= mark && state.Count < plan.Goal)
                AnnounceToAll($"World objective, {plan.Title}: {state.Count} of {plan.Goal} {WorldEventsContent.Plural(plan.Kind)} defeated across Kingsland.");
        }
        if (state.Count < plan.Goal) return;
        var now = LiveWorld.Now;
        state.CompletedAt = now;
        state.RewardUntil = now.AddHours(plan.Hours);
        AnnounceToAll($"World objective complete: {plan.Title}! {who} struck down the last {plan.Kind}. " +
                      (plan.Experience > 1 ? $"Every kill earns {plan.Experience:0.##}x experience until {state.RewardUntil.Value.ToString("ddd HH:mm", CultureInfo.InvariantCulture)}." : "Well done, Kingsland."));
        Log.Info($"World objective '{plan.Title}' (round {state.Round}) completed; last blow by {who}.");
    }

    /// <summary>From the live world's tick: an objective met long enough ago starts its next round.</summary>
    private void RenewObjectives()
    {
        var now = LiveWorld.Now; var changed = false;
        foreach (var plan in ArrivedObjectives().Where(o => o.RepeatDays > 0))
        {
            var state = Objectives.Of(plan.Title);
            if (state.CompletedAt is not { } done || now < done.AddDays(plan.RepeatDays)) continue;
            state.Round++; state.Count = 0; state.CompletedAt = null; state.LastBlow = "";
            AnnounceToAll($"A new round of the world objective {plan.Title} has begun: {plan.Goal} {WorldEventsContent.Plural(plan.Kind)} to defeat. @objectives says how it goes.");
            changed = true;
        }
        if (changed) Objectives.Save();
    }

    private string ObjectiveLine(LiveWorld.ObjectivePlan plan)
    {
        var state = Objectives.Of(plan.Title);
        var now = LiveWorld.Now;
        if (state.CompletedAt is null)
            return $"{plan.Title}: {state.Count} of {plan.Goal} {WorldEventsContent.Plural(plan.Kind)} defeated. {plan.Text}";
        var reward = state.RewardUntil is { } until && now < until && plan.Experience > 1
            ? $" Every kill earns {plan.Experience:0.##}x experience until {until.ToString("ddd HH:mm", CultureInfo.InvariantCulture)}." : "";
        var again = plan.RepeatDays > 0 ? $" It begins again on {state.CompletedAt.Value.AddDays(plan.RepeatDays).ToString("ddd d MMM", CultureInfo.InvariantCulture)}." : "";
        return $"{plan.Title}: complete (round {state.Round}; the last blow by {state.LastBlow}).{reward}{again}";
    }

    /// <summary><c>@objectives</c>, and with --dev <c>@objective add N</c> (counts N kills toward the first unmet objective).</summary>
    private bool HandleObjectiveCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (command.Equals("@objectives", StringComparison.OrdinalIgnoreCase) || command.Equals("@objective", StringComparison.OrdinalIgnoreCase))
        {
            var plans = ArrivedObjectives().ToList();
            if (plans.Count == 0) { client.Send(Script2002.Chat("Kingsland has no world objectives yet.", 8)); return true; }
            foreach (var plan in plans) SayLong(client, ObjectiveLine(plan));
            return true;
        }
        if (DevFor(client) && command.StartsWith("@objective add ", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(command["@objective add ".Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count is > 0 and <= 10000)
        {
            var plan = ArrivedObjectives().FirstOrDefault(o => Objectives.Of(o.Title).CompletedAt is null);
            if (plan is null) { client.Send(Script2002.Chat("No world objective is open.", 8)); return true; }
            AdvanceObjective(plan, Objectives.Of(plan.Title), count, client.Playing?.Name ?? "the host");
            Objectives.Save();
            client.Send(Script2002.Chat($"{plan.Title}: {Objectives.Of(plan.Title).Count} of {plan.Goal}.", 8));
            return true;
        }
        return false;
    }
}
