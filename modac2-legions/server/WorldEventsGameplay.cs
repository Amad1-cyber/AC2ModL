// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's world events (see <see cref="WorldEventsContent"/>): raids on towns and roaming bosses, on separate timers, and
/// the storyline chapter told to everyone who enters the world. Raiders and bosses are creatures the 2002 data has, made
/// while the server runs (<see cref="WorldActor.Temporary"/>): scenes show them like any other, kills give their normal
/// experience, gold and loot, and they never come back once dead or once their event is over.
/// </summary>
internal sealed partial class GameServer
{
    private WorldEventsContent? _events;
    private float _nextRaidAt = float.NaN, _nextBossAt = float.NaN;
    private int _raidTurn;
    private ulong _eventActorSequence;
    private ActiveRaid? _raid;
    private ActiveBoss? _boss;

    private sealed class ActiveRaid
    {
        public required WorldEventsContent.Town Town { get; init; }
        public required List<ulong> Raiders { get; init; }
        public required string Band { get; init; }
        public required float EndsAt { get; init; }
    }

    private sealed class ActiveBoss
    {
        public required ulong Id { get; init; }
        public required string Name { get; init; }
        public required List<Placement> Waypoints { get; init; }
        public required string Where { get; init; }
        public required float EndsAt { get; init; }
        public float NextRoam { get; set; }
    }

    private WorldEventsContent Events => _events ??= LoadEvents();

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private static WorldEventsContent LoadEvents()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "content", "events.json");
        if (!File.Exists(path)) { Log.Info("World events: no content/events.json, so no raids, roaming bosses or storyline."); return WorldEventsContent.Empty; }
        try
        {
            var content = WorldEventsContent.Parse(File.ReadAllText(path), problem => Log.Warn("World events: " + problem));
            Log.Info($"World events: raids on {content.Towns.Count} town(s) every {content.Raids?.EveryMinutes ?? 0:0} min, a roaming boss every " +
                     $"{content.Bosses?.EveryMinutes ?? 0:0} min; storyline: {content.Chapters.Count} chapter(s), now " +
                     $"{(content.Current(Today) is { } chapter ? $"chapter {chapter.Number}, \"{chapter.Title}\"" : "none")}.");
            return content;
        }
        catch (JsonException ex)
        {
            Log.Warn($"World events: content/events.json could not be read ({ex.Message}); no raids, bosses or storyline.");
            return WorldEventsContent.Empty;
        }
    }

    private void AnnounceToAll(string text)
    {
        foreach (var listener in _clients.Values.Where(c => c.Playing is not null)) SayLong(listener, text);
    }

    /// <summary>Sends a long text in sentence-sized chat lines, so no line is longer than the chat window shows comfortably.</summary>
    private static void SayLong(Connection client, string text)
    {
        var line = new System.Text.StringBuilder();
        foreach (var sentence in System.Text.RegularExpressions.Regex.Split(text, @"(?<=[.!?:])\s+"))
        {
            if (line.Length > 0 && line.Length + sentence.Length + 1 > 220) { client.Send(Script2002.Chat(line.ToString(), 8)); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(sentence);
        }
        if (line.Length > 0) client.Send(Script2002.Chat(line.ToString(), 8));
    }

    /// <summary>What is going on: the chapter, and any raid or boss under way. Told to a player entering the world, and by @news.</summary>
    private void TellStory(Connection client, bool withTimes = false)
    {
        if (Events.Current(Today) is { } chapter) SayLong(client, $"[Kingsland] Chapter {chapter.Number}: {chapter.Title}. {chapter.Text}");
        if (_raid is { } raid) client.Send(Script2002.Chat($"[Kingsland] Right now {raid.Band} are raiding {raid.Town.Name}.", 8));
        if (_boss is { } boss) client.Send(Script2002.Chat($"[Kingsland] Right now a {boss.Name} roams {boss.Where}.", 8));
        if (_incursion is { } incursion) client.Send(Script2002.Chat($"[Kingsland] {incursion.Plan.Title} is under way at {incursion.Plan.Region}, wave {incursion.Wave}/{incursion.Plan.Waves.Length + 1}. @incursions shows its progress.", 8));
        if (!withTimes) return;
        string In(float at) => float.IsFinite(at) && at < float.MaxValue ? $"in about {Math.Max(1, Math.Ceiling((at - Elapsed) / 60)):0} minutes" : "not at all";
        var parts = new List<string>();
        if (Events.Raids is not null && _raid is null) parts.Add($"the next raid is expected {In(_nextRaidAt)}");
        if (Events.Bosses is not null && _boss is null) parts.Add($"the next roaming boss {In(_nextBossAt)}");
        if (parts.Count > 0) client.Send(Script2002.Chat($"[Kingsland] {char.ToUpperInvariant(parts[0][0])}{string.Join("; ", parts)[1..]}.", 8));
        if (Events.Next(Today) is { } next) client.Send(Script2002.Chat($"[Kingsland] Chapter {next.Number}, \"{next.Title}\", begins on {next.Starts:d MMMM yyyy}.", 8));
    }

    /// <summary>Every tick: starts raids and bosses when they are due (and someone is in the world to meet them), moves a boss
    /// on its rounds, and ends what has run out of time.</summary>
    private void TickWorldEvents(float elapsed)
    {
        if (_world is null) return;
        TickIncursions(elapsed);
        var events = Events;
        if (float.IsNaN(_nextRaidAt)) _nextRaidAt = events.Raids is { } r && events.Towns.Count > 0 ? elapsed + r.FirstAfterMinutes * 60 : float.MaxValue;
        if (float.IsNaN(_nextBossAt)) _nextBossAt = events.Bosses is { } b && events.Towns.Count > 0 ? elapsed + b.FirstAfterMinutes * 60 : float.MaxValue;
        var anyone = _clients.Values.Any(c => c.SceneReady && c.Playing is not null);
        if (elapsed >= _nextRaidAt)
        {
            _nextRaidAt = elapsed + (anyone ? events.Raids!.EveryMinutes * 60 : 60);
            if (anyone && _raid is null) StartRaid(null, events.Raids!.Raiders);
        }
        if (elapsed >= _nextBossAt)
        {
            _nextBossAt = elapsed + (anyone ? events.Bosses!.EveryMinutes * 60 : 60);
            if (anyone && _boss is null) StartBoss(null);
        }
        if (_raid is { } raid && elapsed >= raid.EndsAt) EndRaid();
        if (_boss is { } boss)
        {
            if (elapsed >= boss.EndsAt) EndBoss();
            else if (elapsed >= boss.NextRoam) Roam(boss);
        }
    }

    private WorldActor SpawnEventCreature(WorldActor template, Placement at, Placement home, string name, StringInfo? nativeName,
        uint level, uint maximum, uint damage, uint experience, float scale)
    {
        ulong id;
        do id = 0x8140EE0000000000UL | ++_eventActorSequence; while (_world!.Population.Actors.ContainsKey(id));
        at = _world.Population.Surfaces.NearestGround(at) ?? at;
        home = _world.Population.Surfaces.NearestGround(home) ?? at;
        var actor = new WorldActor
        {
            Id = id, Entity = template.Entity, Visual = template.Visual, Type = template.Type,
            At = at, SpawnAt = home, Orientation = template.Orientation, Scale = scale, Name = name, NativeName = nativeName,
            Level = level, Maximum = Math.Max(1, maximum), Health = Math.Max(1, maximum), Damage = Math.Max(1, damage), Xp = Math.Max(1, experience),
            Perception = template.Perception, Homesick = template.Homesick, Temporary = true
        };
        _world.Population.Add(actor);
        return actor;
    }

    /// <summary>Takes an event's creature out of the world and out of every view.</summary>
    private void RemoveEventCreature(ulong id)
    {
        RemoveCorpseLoot(id); // its loot window and items first, then the corpse (see Connection.OpenLoot)
        foreach (var observer in _clients.Values.Where(c => c.Visible.Contains(id))) { observer.Send(DestroyObject(id)); observer.Visible.Remove(id); }
        _world?.Population.Remove(id);
    }

    private Placement Centre(WorldEventsContent.Town town) => new(town.Cell, town.X, town.Y, town.Z, 0);

    /// <summary>
    /// A raid on a town: the one nearest <paramref name="near"/> (a development aid), or the next in turn. The weakest kind of
    /// creature placed near the town gathers 40-140 m out, at places where things of the world already stand (so the ground
    /// height is right), walks into the town and fights whoever it finds there. Returns why it could not start, or null.
    /// </summary>
    private string? StartRaid(Placement? near, int raiders)
    {
        var events = Events;
        if (_world is null || events.Raids is not { } rules || events.Towns.Count == 0) return "No town can be raided (content/events.json).";
        if (_raid is { } under) return $"A raid on {under.Town.Name} is already under way.";
        var town = near is { } at ? events.Towns.OrderBy(t => WorldPopulation.Distance(at, Centre(t))).First() : events.Towns[_raidTurn++ % events.Towns.Count];
        var centre = Centre(town);
        var locals = _world.Population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.Perception > 0 &&
                OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) && WorldPopulation.Distance(a.SpawnAt, centre) <= rules.NearbyMetres).ToList();
        if (locals.Count == 0) return $"No creatures live near {town.Name} to raid it.";
        var template = locals.GroupBy(a => a.Entity).OrderBy(g => g.Min(a => a.Level)).ThenBy(g => g.Min(a => a.Maximum)).First()
            .OrderBy(a => WorldPopulation.Distance(a.SpawnAt, centre)).First();
        // The ring is measured on the ground: a spot up a slope is no further out of town for being higher (3D, one 39 m out
        // passed as 40 m, and a raid could gather inside the ring).
        float FromCentre(Placement p) => NpcLifeContent.Apart(p.Cell, p.X, p.Y, centre.Cell, centre.X, centre.Y);
        bool InRing(Placement p) => FromCentre(p) is var d && d >= rules.ApproachFrom && d <= rules.ApproachTo;
        var gathering = _world.Population.Actors.Values.Where(a => !a.Temporary && OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) && InRing(a.SpawnAt))
            .Select(a => a.SpawnAt).ToList();
        // A spot where something of the world stands may be on a roof or a rock: the raider is put on the nearest ground (up to
        // 20 m away), which can be inside the ring. So a spot counts only once its ground is in the ring too.
        Placement Gathering()
        {
            for (var attempt = 0; attempt < 32 && gathering.Count > 0; attempt++)
            {
                var spot = gathering[Random.Shared.Next(gathering.Count)];
                var grounded = _world.Population.Surfaces.NearestGround(spot) ?? spot;
                if (InRing(grounded)) return grounded;
                gathering.Remove(spot);
            }
            return template.SpawnAt;
        }
        var ids = new List<ulong>();
        for (var i = 0; i < raiders; i++)
        {
            var start = Gathering();
            var gatherUntil = Elapsed + rules.GatherSeconds; // they gather outside first, then march in
            var (cell, x, y) = OutdoorGrid.Offset(town.Cell, town.X, town.Y, Random.Shared.NextSingle() * 12 - 6, Random.Shared.NextSingle() * 12 - 6);
            var raider = SpawnEventCreature(template, start with { Heading = 0 }, new Placement(cell, x, y, town.Z, 0), template.Name, template.NativeName,
                template.Level, template.Maximum, template.Damage, template.Xp, template.Scale);
            raider.NextAttack = gatherUntil; // until then it neither looks for prey nor walks (it still fights back if attacked)
            ids.Add(raider.Id);
        }
        var band = WorldEventsContent.Plural(template.Name);
        _raid = new ActiveRaid { Town = town, Raiders = ids, Band = band, EndsAt = Elapsed + rules.LastsMinutes * 60 };
        AnnounceToAll($"[Kingsland] {band} are raiding {town.Name}! Defend the town.");
        Log.Info($"World event: {raiders} {band} (level {template.Level}) raid {town.Name}.");
        return null;
    }

    private void EndRaid()
    {
        if (_raid is not { } raid) return;
        _raid = null;
        foreach (var id in raid.Raiders.Where(id => _world!.Population.Actors.TryGetValue(id, out var r) && r.Health > 0).ToList())
            RemoveEventCreature(id);
        AnnounceToAll($"[Kingsland] The {raid.Band} withdraw from {raid.Town.Name}.");
        Log.Info($"World event: the raid on {raid.Town.Name} ended without being beaten.");
    }

    /// <summary>
    /// A roaming boss: a stronger, larger version of a creature placed near a town (near <paramref name="near"/> as a
    /// development aid). It wanders between places where things of the world stand within its roaming distance, is
    /// announced with a rough location, and gives the boosted experience and gold of its strength when defeated.
    /// </summary>
    private string? StartBoss(Placement? near)
    {
        var events = Events;
        if (_world is null || events.Bosses is not { } rules || events.Towns.Count == 0) return "No roaming boss is set up (content/events.json).";
        if (_boss is { } roaming) return $"A {roaming.Name} is already roaming {roaming.Where}.";
        var town = near is { } at ? events.Towns.OrderBy(t => WorldPopulation.Distance(at, Centre(t))).First() : events.Towns[Random.Shared.Next(events.Towns.Count)];
        var centre = Centre(town);
        var candidates = _world.Population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.Health > 0 && a.Perception > 0 &&
                OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) && WorldPopulation.Distance(a.SpawnAt, centre) <= rules.WithinMetres).ToList();
        if (candidates.Count == 0) return $"No creatures live near {town.Name} to grow a boss from.";
        var template = near is { } here ? candidates.OrderBy(a => WorldPopulation.Distance(a.SpawnAt, here)).First() : candidates[Random.Shared.Next(candidates.Count)];
        var waypoints = _world.Population.Actors.Values.Where(a => !a.Temporary && OutdoorGrid.IsOutdoor(a.SpawnAt.Cell) &&
                WorldPopulation.Distance(a.SpawnAt, template.SpawnAt) <= rules.RoamMetres).Select(a => a.SpawnAt).Take(12).ToList();
        if (waypoints.Count == 0) waypoints.Add(template.SpawnAt);
        var name = $"{rules.Title} {template.Name}";
        var boss = SpawnEventCreature(template, template.SpawnAt, template.SpawnAt, name, null, template.Level + rules.Levels,
            (uint)Math.Round(template.Maximum * rules.Health), (uint)Math.Round(template.Damage * rules.Damage),
            (uint)Math.Round(template.Xp * rules.Experience), template.Scale * rules.Scale);
        var dx = boss.At.X - town.X + ((int)(boss.At.Cell >> 24) - (int)(town.Cell >> 24)) * OutdoorGrid.Block;
        var dy = boss.At.Y - town.Y + ((int)((boss.At.Cell >> 16) & 255) - (int)((town.Cell >> 16) & 255)) * OutdoorGrid.Block;
        var where = WorldEventsContent.Roughly(dx, dy, town.Name);
        _boss = new ActiveBoss { Id = boss.Id, Name = name, Waypoints = waypoints, Where = where, EndsAt = Elapsed + rules.LastsMinutes * 60,
            NextRoam = Elapsed + rules.RoamSeconds };
        AnnounceToAll($"[Kingsland] A {name} roams {where}. Whoever defeats it earns a great reward.");
        Log.Info($"World event: a {name} (level {boss.Level}, {boss.Maximum} health) roams {where}.");
        return null;
    }

    private void EndBoss()
    {
        if (_boss is not { } boss) return;
        _boss = null;
        if (_world!.Population.Actors.TryGetValue(boss.Id, out var actor) && actor.Health > 0) RemoveEventCreature(boss.Id);
        AnnounceToAll($"[Kingsland] The {boss.Name} has vanished.");
        Log.Info($"World event: the {boss.Name} vanished undefeated.");
    }

    /// <summary>A boss that is not fighting moves on: its home becomes another of its waypoints, and the walk home takes it there.</summary>
    private void Roam(ActiveBoss boss)
    {
        boss.NextRoam = Elapsed + Events.Bosses!.RoamSeconds;
        if (!_world!.Population.Actors.TryGetValue(boss.Id, out var actor) || actor.Health == 0 || actor.Attacker != 0) return;
        var choices = boss.Waypoints.Where(p => WorldPopulation.Distance(p, actor.SpawnAt) > 3).ToList();
        if (choices.Count > 0) actor.SpawnAt = choices[Random.Shared.Next(choices.Count)];
    }

    /// <summary>After a kill: a boss's defeat is told to everyone, and so is a raid beaten when its last raider falls.</summary>
    private void EventCreatureDefeated(SavedCharacter killer, WorldActor actor)
    {
        if (!actor.Temporary) return;
        if (_boss is { } boss && boss.Id == actor.Id)
        {
            _boss = null;
            AnnounceToAll($"[Kingsland] {killer.Name} has defeated the {boss.Name}!");
            Log.Info($"World event: {killer.Name} defeated the {boss.Name}.");
            return;
        }
        if (_raid is { } raid && raid.Raiders.Contains(actor.Id) &&
            raid.Raiders.All(id => !_world!.Population.Actors.TryGetValue(id, out var raider) || raider.Health == 0))
        {
            _raid = null;
            AnnounceToAll($"[Kingsland] {raid.Town.Name} has been defended: the {raid.Band} are beaten.");
            Log.Info($"World event: the raid on {raid.Town.Name} was beaten ({killer.Name} felled the last raider).");
        }
    }
}
