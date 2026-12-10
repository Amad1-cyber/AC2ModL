using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed record IncursionPlan(string Title, string Region, string Species, string Creature, string Leader, int[] Waves);
internal sealed record IncursionContent(float EveryMinutes = 90, float FirstAfterMinutes = 30, float DurationMinutes = 20,
    float IntermissionSeconds = 20, IncursionPlan[]? Encounters = null);

internal sealed partial class GameServer
{
    private IncursionContent _incursionRules = new();
    private readonly List<(IncursionPlan Plan, Placement Centre, WorldActor Template)> _incursionPlans = new();
    private ActiveIncursion? _incursion;
    private float _nextIncursionAt = float.NaN;
    private int _incursionTurn;

    private sealed class ActiveIncursion
    {
        public required IncursionPlan Plan;
        public required Placement Centre;
        public required WorldActor Template;
        public readonly List<ulong> All = new();
        public List<ulong> Current = new();
        public int Wave;
        public float EndsAt, NextWaveAt = float.NaN;
    }

    private void ActivateIncursions()
    {
        if (_world is null) return;
        var path = Path.Combine(AppContext.BaseDirectory, "content", "incursions.json");
        if (!File.Exists(path)) return;
        try
        {
            var rules = JsonSerializer.Deserialize<IncursionContent>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            if (!float.IsFinite(rules.EveryMinutes) || rules.EveryMinutes is < 1 or > 1440 ||
                !float.IsFinite(rules.FirstAfterMinutes) || rules.FirstAfterMinutes is < 0 or > 1440 ||
                !float.IsFinite(rules.DurationMinutes) || rules.DurationMinutes is < 1 or > 120 ||
                !float.IsFinite(rules.IntermissionSeconds) || rules.IntermissionSeconds is < 1 or > 120)
            { Log.Warn("Incursion content has invalid timing rules; encounters disabled."); return; }
            foreach (var plan in rules.Encounters ?? [])
            {
                if (plan is null) { Log.Warn("Incursion content contains an empty encounter; left out."); continue; }
                var template = _world.Population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) &&
                    a.Name.Equals(plan.Creature, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Maximum);
                if (template is null || string.IsNullOrWhiteSpace(plan.Title) || string.IsNullOrWhiteSpace(plan.Region) || string.IsNullOrWhiteSpace(plan.Leader) ||
                    plan.Waves is not { Length: >= 1 and <= 4 } || plan.Waves.Any(n => n is < 1 or > 12) ||
                    !Enum.TryParse<SpeciesType>(plan.Species, true, out var species) || Appearance.Find(species, SexType.Male) is not { } appearance ||
                    _incursionPlans.Any(p => p.Plan.Title.Equals(plan.Title, StringComparison.OrdinalIgnoreCase)))
                { Log.Warn($"Incursion '{plan.Title}' has unavailable creatures, a starting region or invalid waves; left out."); continue; }
                var centre = _world.Population.Surfaces.NearestGround(appearance.Start) ?? appearance.Start;
                _incursionPlans.Add((plan, centre, template));
            }
            _incursionRules = rules;
            Log.Info($"Incursions: {_incursionPlans.Count} authored regional encounters, {_incursionPlans.Sum(p => p.Plan.Waves.Length + 1)} waves including leaders; @incursions lists them.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { Log.Warn($"Incursion content could not be loaded: {ex.Message}"); }
    }

    private string? StartIncursion(Placement? near = null, string title = "")
    {
        if (_incursion is not null) return "An incursion is already under way. @incursions shows its progress.";
        if (_incursionPlans.Count == 0) return "No regional incursions are available.";
        var choices = _incursionPlans.Where(p => title.Length == 0 || p.Plan.Title.Contains(title, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (choices.Length == 0) return "No incursion has that name. @incursions lists the encounters.";
        var selected = near is null ? choices[_incursionTurn++ % choices.Length] : choices.MinBy(p => WorldPopulation.Distance(near, p.Centre));
        _incursion = new ActiveIncursion { Plan = selected.Plan, Centre = selected.Centre, Template = selected.Template,
            EndsAt = Elapsed + _incursionRules.DurationMinutes * 60 };
        AnnounceToAll($"[Kingsland] {selected.Plan.Title} begins at {selected.Plan.Region}! Defeat each wave, then its leader {selected.Plan.Leader}. Use @incursions for progress.");
        SpawnIncursionWave(_incursion);
        return null;
    }

    private void SpawnIncursionWave(ActiveIncursion encounter)
    {
        encounter.Wave++; encounter.NextWaveAt = float.NaN;
        encounter.Current = new();
        var leader = encounter.Wave > encounter.Plan.Waves.Length;
        var count = leader ? 1 : encounter.Plan.Waves[encounter.Wave - 1];
        for (var i = 0; i < count; i++)
        {
            var angle = (i + encounter.Wave * .3f) * 2 * MathF.PI / count;
            var at = OutdoorGrid.Offset(encounter.Centre.Cell, encounter.Centre.X, encounter.Centre.Y, MathF.Cos(angle) * 70, MathF.Sin(angle) * 70);
            var home = OutdoorGrid.Offset(encounter.Centre.Cell, encounter.Centre.X, encounter.Centre.Y, MathF.Cos(angle) * 12, MathF.Sin(angle) * 12);
            var template = encounter.Template;
            var actor = SpawnEventCreature(template, new Placement(at.Cell, at.X, at.Y, encounter.Centre.Z, 0),
                new Placement(home.Cell, home.X, home.Y, encounter.Centre.Z, 0), leader ? encounter.Plan.Leader : template.Name,
                leader ? null : template.NativeName, template.Level + (leader ? 2u : 0),
                (uint)Math.Min(uint.MaxValue, (ulong)template.Maximum * (leader ? 4u : 1u)),
                (uint)Math.Min(uint.MaxValue, (ulong)template.Damage * (leader ? 2u : 1u)),
                (uint)Math.Min(uint.MaxValue, (ulong)template.Xp * (leader ? 4u : 1u)), template.Scale * (leader ? 1.25f : 1));
            actor.Homesick = 120; actor.NextAttack = Elapsed + 3;
            actor.Description = $"{encounter.Plan.Title}: wave {encounter.Wave}/{encounter.Plan.Waves.Length + 1}. Authored Kingsland incursion.";
            encounter.Current.Add(actor.Id); encounter.All.Add(actor.Id);
        }
        AnnounceToAll($"[Kingsland] {encounter.Plan.Title}: wave {encounter.Wave}/{encounter.Plan.Waves.Length + 1} ({(leader ? encounter.Plan.Leader : $"{count} {WorldEventsContent.Plural(encounter.Template.Name)}")}) at {encounter.Plan.Region}.");
    }

    private void TickIncursions(float elapsed)
    {
        if (_world is null || _incursionPlans.Count == 0) return;
        if (float.IsNaN(_nextIncursionAt)) _nextIncursionAt = elapsed + _incursionRules.FirstAfterMinutes * 60;
        if (_incursion is { } encounter)
        {
            if (elapsed >= encounter.EndsAt) { EndIncursion(false); return; }
            if (float.IsFinite(encounter.NextWaveAt))
            { if (elapsed >= encounter.NextWaveAt) SpawnIncursionWave(encounter); }
            else if (encounter.Current.All(id => !_world.Population.Actors.TryGetValue(id, out var a) || a.Health == 0))
            {
                if (encounter.Wave > encounter.Plan.Waves.Length) EndIncursion(true);
                else
                {
                    encounter.NextWaveAt = elapsed + _incursionRules.IntermissionSeconds;
                    AnnounceToAll($"[Kingsland] {encounter.Plan.Title}: wave {encounter.Wave} defeated. The next wave arrives in {_incursionRules.IntermissionSeconds:0} seconds.");
                }
            }
        }
        else if (elapsed >= _nextIncursionAt && _clients.Values.Any(c => c.SceneReady && c.Playing is not null))
        { _nextIncursionAt = elapsed + _incursionRules.EveryMinutes * 60; StartIncursion(); }
    }

    private void EndIncursion(bool victory)
    {
        if (_incursion is not { } encounter) return;
        _incursion = null;
        _nextIncursionAt = Elapsed + _incursionRules.EveryMinutes * 60;
        if (!victory) foreach (var id in encounter.All.ToArray()) RemoveEventCreature(id);
        // Victory leaves the defeated leader's normal loot available until corpse expiry.
        AnnounceToAll(victory ? $"[Kingsland] {encounter.Plan.Title} has been repelled! {encounter.Plan.Leader} is defeated and {encounter.Plan.Region} is safe again."
            : $"[Kingsland] {encounter.Plan.Title} withdraws from {encounter.Plan.Region}; the defenders did not defeat its leader in time.");
    }

    private bool HandleIncursionCommand(Connection client, string text)
    {
        if (!text.Trim().Equals("@incursions", StringComparison.OrdinalIgnoreCase)) return false;
        if (_incursion is { } current)
        {
            var alive = current.Current.Count(id => _world!.Population.Actors.TryGetValue(id, out var actor) && actor.Health > 0);
            client.Send(Script2002.Chat($"{current.Plan.Title} at {current.Plan.Region}: wave {current.Wave}/{current.Plan.Waves.Length + 1}, {alive} enemy/enemies remain; {Math.Max(0, (current.EndsAt - Elapsed) / 60):0.0} minutes left.", 8));
        }
        else client.Send(Script2002.Chat("No incursion is under way. Scheduled encounters rotate through the three starting regions while players are online.", 8));
        foreach (var p in _incursionPlans)
            client.Send(Script2002.Chat($"{p.Plan.Title} - {p.Plan.Region}: {string.Join(", ", p.Plan.Waves)} raiders, then {p.Plan.Leader} ({p.Template.Name}).", 8));
        return true;
    }
}
