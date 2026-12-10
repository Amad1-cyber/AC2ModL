// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's live world (<c>content/updates.json</c>, written for Kingsland and edited by the host): the monthly content updates
/// Turbine made on the live servers are not in the game files, so Kingsland has its own. Each update has the date it arrives and
/// can bring new creatures (camps of kinds the 2002 data can draw, at named places), new dungeons (an unpopulated 2002 dungeon
/// landblock given creatures, and a portal in the portal halls), new quests (hunts from people already placed), new equipment
/// (2002 items for vendors and creature loot), world changes (areas cleared), skill and combat balancing, and community events
/// (dated windows with more experience or loot, or a gathering boss). Every update whose date has come applies; the latest
/// balancing wins. The clock can be set for tests (<c>--live-now</c>).
/// </summary>
internal sealed class LiveWorld
{
    // ---- the clock ----------------------------------------------------------------------------------------------------------

    private static TimeSpan _offset;
    /// <summary>The live world's local time (the real clock, unless a test set another with <see cref="SetNow"/>).</summary>
    public static DateTime Now => DateTime.Now + _offset;
    public static DateOnly Today => DateOnly.FromDateTime(Now);
    public static void SetNow(DateTime now) => _offset = now - DateTime.Now;

    // ---- the content ----------------------------------------------------------------------------------------------------------

    internal sealed record Place(string Name, uint Cell, float X, float Y, float Z);
    /// <summary>A camp; <see cref="Level"/> (0: the kind's own) scales its creatures' level, health, damage and experience.</summary>
    /// <summary>
    /// <see cref="As"/> (optional): the kind whose body and stats a camp of a creature the captures never saw copies, under <see cref="Kind"/>'s own name
    /// (Eshek, the Barbed One as a Venar Scraven); <see cref="Health"/> (0: the kind's own) is its health in the game's units.
    /// </summary>
    internal sealed record CreatureGroup(string Kind, int Count, string Near, float Metres, string Toward, float Spread, uint Level = 0, string As = "", uint Health = 0);
    /// <summary>A person an update brings to a place (0.4.39: Mijeeko in Arwic), drawn like the other rebuilt townsfolk.</summary>
    internal sealed record PersonPlan(string Name, string Near, float Metres, string Toward, string Species, string Sex, string Text)
    {
        /// <summary>The body's sliders by trait name (PhysiqueType: FrillColor, FaceDetail, SkinDetail, Height, ...), 0 to 1 (Build
        /// and Height 0.5 to 1.5): optional appearance sliders for authored townspeople.</summary>
        public Dictionary<uint, float> Physique { get; init; } = new();
    }
    /// <summary>A new dungeon; <see cref="Warden"/> (optional) names the kind that is its warden instead of its strongest creature.</summary>
    internal sealed record DungeonPlan(uint Landblock, string Name, List<(string Kind, int Count)> Creatures, string Warden = "", bool Restored = false);
    /// <summary>
    /// A quest an update brings. <see cref="Type"/>: "hunt" (defeat <see cref="Goal"/> of <see cref="Kind"/>), "collect" (bring
    /// <see cref="Goal"/> of <see cref="Item"/>, which corpses of <see cref="Kind"/> hold for whoever is on it, <see cref="Chance"/>
    /// a kill) or "warden" (defeat the warden of <see cref="Dungeon"/>). <see cref="Reward"/>: an item definition given with the
    /// experience. <see cref="Chapter"/>: offered from that storyline chapter on. <see cref="Kingdom"/>: for members of that
    /// kingdom, or of any ("any"). <see cref="After"/>: the title of a quest that must be done first.
    /// </summary>
    internal sealed record QuestPlan(string Giver, string Title, string Text, string Kind, uint Goal, uint Level, uint XpPercent, uint RepeatMinutes,
        string Type = "hunt", string Item = "", double Chance = 1, string Dungeon = "", uint Reward = 0, int Chapter = 0, string Kingdom = "", string After = "",
        string RewardName = "", string RewardText = "", int RewardArmour = -1, int RewardXpBonus = 0, bool Once = false, string To = "", float Metres = 8);
    internal sealed record EquipmentPlan(uint Item, string? Vendor, uint Price, string? LootKind, uint Weight);
    internal sealed record ClearPlan(string Near, float Metres, uint AboveLevel, string? Kind, string Text);
    internal sealed record Balance(float PlayerDamage, float CreatureDamage, float Experience, Dictionary<string, float> Skills);
    internal sealed record CommunityEvent(string Title, DateTime Starts, DateTime Ends, float Experience, int Loot, string? BossNear, string Text);
    /// <summary>
    /// A world objective (0.4.52, <see cref="WorldObjectiveStore"/>): <see cref="Goal"/> of <see cref="Kind"/> defeated by anyone
    /// across Kingsland; then <see cref="Experience"/> times the experience for <see cref="Hours"/>, and a new round after
    /// <see cref="RepeatDays"/> (0: never).
    /// </summary>
    internal sealed record ObjectivePlan(string Title, string Kind, uint Goal, float Experience, float Hours, int RepeatDays, string Text);
    internal sealed record Update(int Number, DateOnly Starts, string Title, string Notes, string? Chapter, List<CreatureGroup> Creatures,
        List<DungeonPlan> Dungeons, List<QuestPlan> Quests, List<EquipmentPlan> Equipment, List<ClearPlan> Clears, Balance? Balance,
        List<CommunityEvent> Community, List<PersonPlan>? People = null)
    {
        public List<ObjectivePlan> Objectives { get; init; } = [];
    }

    public List<Place> Places { get; } = new();
    public List<Update> Updates { get; } = new();
    public static readonly LiveWorld Empty = new();
    public static readonly Balance Neutral = new(1, 1, 1, new(StringComparer.OrdinalIgnoreCase));

    /// <summary>The updates that have arrived by <paramref name="today"/>, oldest first.</summary>
    public IEnumerable<Update> Arrived(DateOnly today) => Updates.Where(u => u.Starts <= today);
    public Update? Current(DateOnly today) => Updates.LastOrDefault(u => u.Starts <= today);
    public Update? Next(DateOnly today) => Updates.FirstOrDefault(u => u.Starts > today);

    /// <summary>The kind an arrived update names as a dungeon's warden, if any (the latest update's word).</summary>
    public string? WardenKind(uint landblock, DateOnly today) =>
        Arrived(today).SelectMany(u => u.Dungeons).LastOrDefault(d => d.Landblock == landblock && d.Warden.Length > 0)?.Warden;

    /// <summary>The balancing in force: each arrived update's values over the earlier ones (skills merged by name).</summary>
    public Balance BalanceOn(DateOnly today)
    {
        var result = Neutral with { Skills = new(StringComparer.OrdinalIgnoreCase) };
        foreach (var b in Arrived(today).Select(u => u.Balance).OfType<Balance>())
        {
            result = result with { PlayerDamage = b.PlayerDamage, CreatureDamage = b.CreatureDamage, Experience = b.Experience };
            foreach (var (skill, factor) in b.Skills) result.Skills[skill] = factor;
        }
        return result;
    }

    /// <summary>Community events of the arrived updates that are on at <paramref name="now"/>.</summary>
    public IEnumerable<CommunityEvent> Active(DateTime now) =>
        Arrived(DateOnly.FromDateTime(now)).SelectMany(u => u.Community).Where(e => e.Starts <= now && now < e.Ends);

    /// <summary>Community events still to come (of updates that have arrived or will), soonest first.</summary>
    public IEnumerable<CommunityEvent> Upcoming(DateTime now) => Updates.SelectMany(u => u.Community).Where(e => e.Starts > now).OrderBy(e => e.Starts);

    public Place? PlaceNamed(string name) => Places.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static LiveWorld Load(string path)
    {
        if (!File.Exists(path)) { Log.Info("Live world: no content/updates.json, so there are no content updates."); return Empty; }
        try
        {
            var live = Parse(File.ReadAllText(path), problem => Log.Warn("Live world: " + problem));
            AddRestoredDungeons(live, Path.Combine(Path.GetDirectoryName(path) ?? "", "dungeon-restore.json"));
            return live;
        }
        catch (JsonException ex) { Log.Warn($"Live world: content/updates.json could not be read ({ex.Message}); no content updates."); return Empty; }
    }

    /// <summary>
    /// content/dungeon-restore.json (1 December 2026, your "update/restore/refresh all enemies ... for the worlds places"): the dungeons the 2002 data
    /// has rooms for and the captures never filled, added to the first update's dungeons (the one that arrived first, so they are there from the start).
    /// </summary>
    private static void AddRestoredDungeons(LiveWorld live, string path)
    {
        if (live.Updates.Count == 0 || !File.Exists(path)) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var added = new List<DungeonPlan>();
            if (document.RootElement.TryGetProperty("dungeons", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var d in list.EnumerateArray())
                {
                    var block = uint.TryParse((d.TryGetProperty("landblock", out var b) ? b.GetString() ?? "" : "").Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;
                    var name = d.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var creatures = d.TryGetProperty("creatures", out var c) && c.ValueKind == JsonValueKind.Array
                        ? c.EnumerateArray().Select(x => (Kind: x.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "", Count: x.TryGetProperty("count", out var q) && q.TryGetInt32(out var count) ? Math.Clamp(count, 0, 60) : 0))
                            .Where(x => x.Kind.Length > 0 && x.Count > 0).ToList()
                        : [];
                    if (block is > 0 and <= 0xFFFF && name.Length > 0 && creatures.Count > 0 && !live.Updates.SelectMany(u => u.Dungeons).Any(x => x.Landblock == block))
                        added.Add(new DungeonPlan(block, name, creatures, Restored: true));
                }
            live.Updates[0] = live.Updates[0] with { Dungeons = [.. live.Updates[0].Dungeons, .. added] };
        }
        catch (JsonException ex) { Log.Warn($"Live world: content/dungeon-restore.json could not be read ({ex.Message}); no dungeons are restored."); }
    }

    /// <summary>Reads the content file; a malformed part is left out with a warning rather than guessed.</summary>
    public static LiveWorld Parse(string json, Action<string>? problem = null)
    {
        var live = new LiveWorld();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        static string S(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static float F(JsonElement e, string key, float fallback) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f) ? f : fallback;
        static uint Hex(string text) => uint.TryParse(text.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;
        static IEnumerable<JsonElement> List(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
        static DateTime? When(string text) => DateTime.TryParseExact(text, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

        foreach (var p in List(root, "places"))
        {
            var cell = Hex(S(p, "cell"));
            if (S(p, "name") is { Length: > 0 } name && cell != 0 && float.IsFinite(F(p, "x", float.NaN)) && float.IsFinite(F(p, "y", float.NaN)))
                live.Places.Add(new Place(name, cell, F(p, "x", 0), F(p, "y", 0), F(p, "z", 0)));
            else problem?.Invoke($"place '{S(p, "name")}' is left out: it needs a name, a cell, x, y and z");
        }
        foreach (var u in List(root, "updates"))
        {
            if (!DateOnly.TryParseExact(S(u, "starts"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var starts) || S(u, "title") is not { Length: > 0 } title)
            { problem?.Invoke($"update {live.Updates.Count + 1} is left out: it needs a start date (yyyy-mm-dd) and a title"); continue; }
            string? Known(string near, string what)
            {
                if (live.PlaceNamed(near) is not null) return near;
                problem?.Invoke($"'{title}': {what} near '{near}' is left out: name one of the places");
                return null;
            }
            var creatures = List(u, "creatures").Select(c => (Kind: S(c, "kind"), Count: (int)F(c, "count", 0), Near: S(c, "near"), M: F(c, "metres", 60),
                    Toward: S(c, "toward"), Spread: F(c, "spread", 12), Level: (uint)Math.Clamp(F(c, "level", 0), 0, 60), As: S(c, "as"),
                    Health: (uint)Math.Clamp(F(c, "health", 0), 0, 1_000_000)))
                .Where(c => c.Kind.Length > 0 && c.Count is > 0 and <= 40 && Known(c.Near, $"the {c.Kind} camp") is not null)
                .Select(c => new CreatureGroup(c.Kind, c.Count, c.Near, Math.Clamp(c.M, 0, 2000), c.Toward.Length > 0 ? c.Toward : "north", Math.Clamp(c.Spread, 2, 80), c.Level, c.As, c.Health)).ToList();
            var people = List(u, "people").Select(p => new PersonPlan(S(p, "name").Trim(), S(p, "near"), Math.Clamp(F(p, "metres", 10), 0, 500),
                    S(p, "toward") is { Length: > 0 } toward ? toward : "east", S(p, "species") is { Length: > 0 } species ? species : "Human",
                    S(p, "sex") is { Length: > 0 } sex ? sex : "male", S(p, "text"))
                    { Physique = p.TryGetProperty("physique", out var look) && look.ValueKind == JsonValueKind.Object
                        ? look.EnumerateObject().Where(t => Enum.TryParse<PhysiqueType>(t.Name, true, out _) && t.Value.ValueKind == JsonValueKind.Number)
                            .ToDictionary(t => (uint)Enum.Parse<PhysiqueType>(t.Name, true), t => (float)t.Value.GetDouble())
                        : new() })
                .Where(p => p.Name.Length is > 0 and <= 40 && Known(p.Near, $"{p.Name}'s place") is not null).ToList();
            var dungeons = List(u, "dungeons").Select(d => new DungeonPlan(Hex(S(d, "landblock")), S(d, "name"),
                    List(d, "creatures").Select(c => (S(c, "kind"), Math.Clamp((int)F(c, "count", 0), 0, 60))).Where(c => c.Item1.Length > 0 && c.Item2 > 0).ToList(),
                    S(d, "warden").Trim()))
                .Where(d => d.Landblock is > 0 and <= 0xFFFF && d.Name.Length > 0 && d.Creatures.Count > 0).ToList();
            foreach (var d in dungeons.Where(d => d.Warden.Length > 0 && !d.Creatures.Any(c => c.Kind.Equals(d.Warden, StringComparison.OrdinalIgnoreCase))))
                problem?.Invoke($"'{title}': {d.Name}'s warden '{d.Warden}' is not one of its creatures, so its strongest creature is its warden");
            var quests = List(u, "quests").Select(q => new QuestPlan(S(q, "giver"), S(q, "title"), S(q, "text"), S(q, "kind"),
                    (uint)Math.Clamp(F(q, "goal", 5), 1, 100), (uint)Math.Clamp(F(q, "level", 1), 1, 60), (uint)Math.Clamp(F(q, "xpPercent", 20), 1, 200),
                    (uint)Math.Clamp(F(q, "repeatMinutes", 0), 0, 100000),
                    S(q, "type") is { Length: > 0 } type ? type.ToLowerInvariant() : "hunt", S(q, "item"), Math.Clamp(F(q, "chance", 1), 0.01, 1),
                    S(q, "dungeon"), Hex(S(q, "reward")), (int)Math.Clamp(F(q, "chapter", 0), 0, 1000), S(q, "kingdom"), S(q, "after"),
                    S(q, "rewardName"), S(q, "rewardText"), (int)Math.Clamp(F(q, "rewardArmour", -1), -1, 100), (int)Math.Clamp(F(q, "rewardXpBonus", 0), 0, 100),
                    q.TryGetProperty("once", out var once) && once.ValueKind == JsonValueKind.True, S(q, "to"), Math.Clamp(F(q, "metres", 8), 3, 40)))
                .Where(q => q.Giver.Length > 0 && q.Title.Length > 0 && q.Text.Length > 0 && q.Type switch
                {
                    "hunt" => q.Kind.Length > 0,
                    "collect" => q.Kind.Length > 0 && q.Item.Length > 0,
                    "warden" => q.Dungeon.Length > 0,
                    "escort" => Known(q.To, $"the escort '{q.Title}'") is not null,
                    _ => false
                }).ToList();
            var equipment = List(u, "equipment").Select(e => new EquipmentPlan(Hex(S(e, "item")), S(e, "vendor") is { Length: > 0 } v ? v : null,
                    (uint)Math.Clamp(F(e, "price", 40), 1, 100000), S(e, "loot") is { Length: > 0 } l ? l : null, (uint)Math.Clamp(F(e, "weight", 1), 1, 1000)))
                .Where(e => e.Item != 0 && (e.Vendor is not null || e.LootKind is not null)).ToList();
            var clears = List(u, "clear").Select(c => new ClearPlan(S(c, "near"), Math.Clamp(F(c, "metres", 50), 5, 500), (uint)Math.Clamp(F(c, "aboveLevel", 0), 0, 100),
                    S(c, "kind") is { Length: > 0 } k ? k : null, S(c, "text")))
                .Where(c => Known(c.Near, "a clearing") is not null).ToList();
            Balance? balance = null;
            if (u.TryGetProperty("balance", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                var skills = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                if (b.TryGetProperty("skills", out var s) && s.ValueKind == JsonValueKind.Object)
                    foreach (var entry in s.EnumerateObject())
                        if (entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetSingle(out var factor) && factor is >= 0.1f and <= 10) skills[entry.Name] = factor;
                balance = new Balance(Math.Clamp(F(b, "playerDamage", 1), 0.1f, 10), Math.Clamp(F(b, "creatureDamage", 1), 0.1f, 10),
                    Math.Clamp(F(b, "experience", 1), 0.1f, 10), skills);
            }
            var community = new List<CommunityEvent>();
            foreach (var c in List(u, "community"))
            {
                if (S(c, "title") is not { Length: > 0 } eventTitle || When(S(c, "starts")) is not { } from || When(S(c, "ends")) is not { } to || to <= from)
                { problem?.Invoke($"'{title}': a community event is left out: it needs a title, a start and a later end (yyyy-mm-dd hh:mm)"); continue; }
                var boss = S(c, "boss") is { Length: > 0 } near ? Known(near, $"'{eventTitle}' boss") : null;
                community.Add(new CommunityEvent(eventTitle, from, to, Math.Clamp(F(c, "experience", 1), 1, 10), (int)Math.Clamp(F(c, "loot", 1), 1, 5), boss, S(c, "text")));
            }
            var objectives = List(u, "objectives").Select(o => new ObjectivePlan(S(o, "title").Trim(), S(o, "kind").Trim(),
                    (uint)Math.Clamp(F(o, "goal", 50), 1, 100000), Math.Clamp(F(o, "experience", 1), 1, 5), Math.Clamp(F(o, "hours", 2), 0, 168),
                    (int)Math.Clamp(F(o, "repeatDays", 0), 0, 365), S(o, "text")))
                .Where(o =>
                {
                    if (o.Title.Length is > 0 and <= 60 && o.Kind.Length > 0) return true;
                    problem?.Invoke($"'{title}': an objective is left out: it needs a title (at most 60 letters) and a kind");
                    return false;
                }).ToList();
            live.Updates.Add(new Update(0, starts, title, S(u, "notes"), S(u, "chapter") is { Length: > 0 } ch ? ch : null, creatures, dungeons, quests,
                equipment, clears, balance, community, people) { Objectives = objectives });
        }
        live.Updates.Sort((a, b) => a.Starts.CompareTo(b.Starts));
        for (var i = 0; i < live.Updates.Count; i++) live.Updates[i] = live.Updates[i] with { Number = i + 1 };
        return live;
    }

    // ---- placing the updates' creatures and dungeons, and clearing --------------------------------------------------------

    /// <summary>A step of <paramref name="metres"/> toward a compass direction ("north", "south-east", …): (east, north).</summary>
    public static (float Dx, float Dy) Step(string toward, float metres)
    {
        var names = new[] { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
        var index = Array.FindIndex(names, n => n.Equals(toward.Replace(' ', '-'), StringComparison.OrdinalIgnoreCase));
        var angle = (index < 0 ? 0 : index) * MathF.PI / 4;
        return (MathF.Sin(angle) * metres, MathF.Cos(angle) * metres);
    }

    /// <summary>The live-world namespace of placement ids: update, group and the creature's number in it.</summary>
    private static ulong IdOf(int update, int group, int n) => 0x8140F70000000000UL | ((ulong)update << 24) | ((ulong)group << 12) | (uint)n;

    private static WorldActor? Template(WorldPopulation population, string kind) =>
        population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.Name.Equals(kind, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Id);

    internal static WorldActor Copy(WorldActor template, ulong id, Placement at) => new()
    {
        Id = id, Entity = template.Entity, Visual = template.Visual, Type = template.Type, At = at, SpawnAt = at,
        Orientation = template.Orientation, Scale = template.Scale, Name = template.Name, NativeName = template.NativeName,
        Level = template.Level, Maximum = template.Maximum, Health = template.Maximum, Damage = template.Damage, Xp = template.Xp,
        Perception = template.Perception, Homesick = template.Homesick, Description = template.Description,
        // A copy of a stand-in (a captured kind restored on its kin's body) is one too: no quest is built on its body's entity.
        Generated = template.Generated
    };

    /// <summary>
    /// The arrived updates' new creature camps and dungeons, and their clearings, applied to the population while it is built
    /// (before the dungeons are found, so a new dungeon gets its portal in the halls and its warden like any other). Returns
    /// what was done, for the log.
    /// </summary>
    public (int Camps, int Creatures, int Dungeons, int Cleared) ApplyPlacements(WorldPopulation population, DateOnly today, Action<string> problem)
    {
        int camps = 0, placed = 0, dungeons = 0, cleared = 0;
        foreach (var update in Arrived(today))
        {
            // World changes: areas cleared of creatures (of a kind, or above a level).
            foreach (var clear in update.Clears)
            {
                var place = PlaceNamed(clear.Near)!; var centre = new Placement(place.Cell, place.X, place.Y, place.Z, 0);
                foreach (var gone in population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.Level > clear.AboveLevel &&
                             (clear.Kind is null || a.Name.Equals(clear.Kind, StringComparison.OrdinalIgnoreCase)) &&
                             WorldPopulation.Distance(centre, a.At) <= clear.Metres).Select(a => a.Id).ToList())
                { population.Actors.Remove(gone); cleared++; }
            }
            // New creatures: a camp of a kind the data draws, around a point a step from a named place.
            for (var g = 0; g < update.Creatures.Count; g++)
            {
                var group = update.Creatures[g];
                if (Template(population, group.As.Length > 0 ? group.As : group.Kind) is not { } template)
                {
                    // Name the kinds this world does have that share a word with it, so the update can be corrected.
                    var words = group.Kind.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 3).ToArray();
                    var alike = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                        .GroupBy(a => a.Name).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} ({g.Count()}, level {g.Min(a => a.Level)})").ToList();
                    problem($"'{update.Title}': no {group.Kind} is in this world, so its camp is left out{(alike.Count > 0 ? $"; kinds like it: {string.Join(", ", alike)}" : "")}");
                    continue;
                }
                var place = PlaceNamed(group.Near)!;
                var (dx, dy) = Step(group.Toward, group.Metres);
                var (centreCell, cx, cy) = OutdoorGrid.Offset(place.Cell, place.X, place.Y, dx, dy);
                for (var n = 0; n < group.Count; n++)
                {
                    // Spread on a sunflower: evenly, never two in one spot.
                    var r = group.Spread * MathF.Sqrt((n + 0.5f) / group.Count); var a = n * 2.39996f;
                    var (cell, x, y) = OutdoorGrid.Offset(centreCell, cx, cy, MathF.Cos(a) * r, MathF.Sin(a) * r);
                    var at = population.Surfaces.NearestGround(new Placement(cell, x, y, place.Z, (byte)(n * 37))) ?? new Placement(cell, x, y, place.Z, 0);
                    var id = IdOf(update.Number, g, n);
                    if (population.Actors.ContainsKey(id)) continue;
                    var made = Copy(template, id, at);
                    if (group.Level > 0 && template.Level > 0 && group.Level != template.Level)
                    {
                        // A camp of the kind at another level: health, damage and experience in proportion.
                        var scale = (float)group.Level / template.Level;
                        made.Level = group.Level; made.Maximum = Math.Max(1u, (uint)Math.Round(template.Maximum * scale)); made.Health = made.Maximum;
                        made.Damage = Math.Max(1u, (uint)(template.Damage * scale)); made.Xp = Math.Max(1u, (uint)(template.Xp * scale));
                    }
                    // A creature the captures never saw (Eshek, the Barbed One), on its kin's body under its own name, with its own health.
                    if (group.As.Length > 0) { made.Name = group.Kind; made.NativeName = null; made.Generated = true; }
                    if (group.Health > 0) { made.Maximum = group.Health; made.Health = made.Maximum; }
                    population.Actors[id] = made;
                    placed++;
                }
                camps++;
            }
            // New people: a rebuilt townsperson (the compatible NPC class, a body of the named species and sex) at a place, with an
            // identity of their own so their quests are theirs alone. Someone of that name already in the world is not doubled.
            var people = update.People ?? [];
            for (var p = 0; p < people.Count; p++)
            {
                var person = people[p];
                if (population.Actors.Values.Any(a => a.IsNpc && a.Name.Equals(person.Name, StringComparison.OrdinalIgnoreCase))) continue;
                var place = PlaceNamed(person.Near)!;
                var (dx, dy) = Step(person.Toward, person.Metres);
                Placement at;
                if (OutdoorGrid.IsIndoor(place.Cell))
                {
                    // A room (the Tumeroks' starting hall): the same room, a few paces off, on its floor where the room has one there.
                    var inRoom = new Placement(place.Cell, place.X + dx, place.Y + dy, place.Z, 0);
                    at = population.Surfaces.NearestGround(inRoom) is { } floor && floor.Cell == place.Cell ? floor : new Placement(place.Cell, place.X, place.Y, place.Z, 0);
                }
                else
                {
                    var (cell, x, y) = OutdoorGrid.Offset(place.Cell, place.X, place.Y, dx, dy);
                    at = population.Surfaces.NearestGround(new Placement(cell, x, y, place.Z, 0)) ?? new Placement(cell, x, y, place.Z, 0);
                }
                var species = Enum.TryParse<SpeciesType>(person.Species, true, out var s) && s is SpeciesType.Human or SpeciesType.Lugian or SpeciesType.Tumerok ? s : SpeciesType.Human;
                var sex = person.Sex.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? SexType.Female : SexType.Male;
                if (Appearance.Find(species, sex) is not { } look) { problem($"'{update.Title}': no look for a {sex} {species}, so {person.Name} is left out"); continue; }
                var id = IdOf(update.Number, 0xF00 + p, 0);
                population.Actors[id] = new WorldActor
                {
                    Id = id, Entity = NpcPopulation.CompatibleEntity, Visual = look.Visual,
                    NpcVisual = Appearance.VisualDesc(new SavedCharacter { Species = species, Sex = sex, Physique = new(person.Physique) }),
                    Type = 0x2004F, Name = person.Name, At = at, SpawnAt = at, RebuiltNpc = true, NpcSourceEntity = 0x4CF00000u | ((uint)update.Number << 8) | (uint)p,
                    Description = person.Text.Length > 0 ? person.Text : "A resident of Kingsland."
                };
                placed++;
            }
            // New dungeons: an unpopulated dungeon landblock of the 2002 data given creatures, spread over its rooms. One whose
            // kinds are not in the world yet (kinds the captures restore by name, the Hovel's Gatherers and Filth King) waits for
            // ApplyDeferredDungeons, after they are restored.
            for (var d = 0; d < update.Dungeons.Count; d++)
            {
                if (update.Dungeons[d].Creatures.Any(c => Template(population, c.Kind) is null)) { _deferred.Add((update, d)); continue; }
                if (PlaceDungeon(population, update, d, problem) is var made and > 0) { placed += made; dungeons++; }
            }
        }
        return (camps, placed, dungeons, cleared);
    }

    /// <summary>The new dungeons <see cref="ApplyPlacements"/> left until the captured creatures are restored.</summary>
    private readonly List<(Update Update, int Index)> _deferred = new();

    /// <summary>The new dungeons whose kinds the captures restore (after RestoreByName): placed now. Returns what was done.</summary>
    public (int Creatures, int Dungeons) ApplyDeferredDungeons(WorldPopulation population, Action<string> problem)
    {
        int placed = 0, dungeons = 0;
        foreach (var (update, d) in _deferred)
            if (PlaceDungeon(population, update, d, problem) is var made and > 0) { placed += made; dungeons++; }
        _deferred.Clear();
        return (placed, dungeons);
    }

    /// <summary>One update's new dungeon: its creatures spread over its rooms, the first near its entrance, the last deepest.</summary>
    private static int PlaceDungeon(WorldPopulation population, Update update, int d, Action<string> problem)
    {
        var plan = update.Dungeons[d];
        if (population.Actors.Values.Any(a => a.IsCreature && a.At.Cell >> 16 == plan.Landblock && OutdoorGrid.IsIndoor(a.At.Cell)))
        { problem($"'{update.Title}': landblock 0x{plan.Landblock:X4} already holds creatures, so {plan.Name} is left out"); return 0; }
        // The rooms with a roof of their own over the floor are the cave; a room that is only the outside of its rock (a floor with nothing over it) is
        // used only when too few rooms have a roof (1 December 2026: most rooms of the big dungeons the captures never filled).
        var rooms = population.Surfaces.RoomFloors(plan.Landblock, roofedOnly: true);
        if (rooms.Count < 4) rooms = population.Surfaces.RoomFloors(plan.Landblock);
        var total = plan.Creatures.Sum(c => c.Count);
        if (rooms.Count < 4) { problem($"'{update.Title}': landblock 0x{plan.Landblock:X4} has {rooms.Count} rooms with a floor, so {plan.Name} is left out"); return 0; }
        var slot = 0; var made = 0;
        foreach (var (kind, count) in plan.Creatures)
        {
            // A missing kind keeps its rooms empty, so the kinds after it still stand as deep as the plan puts them.
            if (Template(population, kind) is not { } template) { problem($"'{update.Title}': no {kind} is in this world for {plan.Name}"); slot += count; continue; }
            for (var n = 0; n < count; n++, slot++)
            {
                var roomIndex = (int)((long)slot * rooms.Count / Math.Max(1, total));
                var room = rooms[roomIndex];
                // Several creatures to one room (fewer rooms than creatures): the others stand in a ring round its point, on its floor, not stacked.
                var sharing = Enumerable.Range(0, slot).Count(s => (int)((long)s * rooms.Count / Math.Max(1, total)) == roomIndex);
                if (sharing > 0)
                {
                    var angle = sharing * 2.399963f; var radius = 1.5f + 0.5f * (sharing / 6);
                    var shifted = room with { X = room.X + MathF.Cos(angle) * radius, Y = room.Y + MathF.Sin(angle) * radius, Z = room.Z + 0.3f };
                    if (population.Surfaces.Ground(shifted) is { } ground && ground.Cell == room.Cell && MathF.Abs(ground.Z - room.Z) < 0.6f) room = ground;
                }
                var id = IdOf(update.Number, 0x800 | d, slot);
                if (population.Actors.ContainsKey(id)) continue;
                population.Actors[id] = Copy(template, id, room);
                made++;
            }
        }
        if (made > 0) DungeonPortals.ExtraNames[plan.Landblock] = plan.Name;
        // MODAC2_DIAG_DUNGEON=76AE: every room of that landblock with its floor and the landscape above it, and each creature placed (1 December
        // 2026, your "fix the cavern The Hovel ... parked above the grounds of it").
        if (Environment.GetEnvironmentVariable("MODAC2_DIAG_DUNGEON") is { Length: > 0 } diag && uint.TryParse(diag, System.Globalization.NumberStyles.HexNumber, null, out var want) && want == plan.Landblock)
        {
            foreach (var cell in rooms.Select(r => r.Cell))
            {
                // the room's upward-facing polygons by height (area m2 per metre of z) and its roof: the lowest downward-facing ones over its floor
                var tris = population.Surfaces.RoomTriangles(cell);
                static float Area(SurfacePlacement.Triangle t) => System.Numerics.Vector3.Cross(t.B - t.A, t.C - t.A).Length() / 2;
                var levels = tris.Where(t => System.Numerics.Vector3.Cross(t.B - t.A, t.C - t.A) is { Z: > 0 } n && n.Z / n.Length() >= 0.57f)
                    .GroupBy(t => (int)MathF.Floor((t.A.Z + t.B.Z + t.C.Z) / 3)).OrderByDescending(g => g.Sum(Area)).Take(4)
                    .Select(g => $"z{g.Key}: {g.Sum(Area):0}m2");
                var roofs = tris.Where(t => System.Numerics.Vector3.Cross(t.B - t.A, t.C - t.A) is { Z: < 0 } n && -n.Z / n.Length() >= 0.57f)
                    .GroupBy(t => (int)MathF.Floor((t.A.Z + t.B.Z + t.C.Z) / 3)).OrderByDescending(g => g.Sum(Area)).Take(3)
                    .Select(g => $"z{g.Key}: {g.Sum(Area):0}m2");
                Log.Info($"Dungeon diag 0x{plan.Landblock:X4}: room 0x{cell:X8} {tris.Length} polygons; floors {string.Join(", ", levels)}; ceilings {string.Join(", ", roofs)}");
            }
            foreach (var room in rooms)
                Log.Info($"Dungeon diag 0x{plan.Landblock:X4}: room 0x{room.Cell:X8} floor ({room.X:0.0}, {room.Y:0.0}, {room.Z:0.0}); landscape above {(population.Surfaces.TerrainHeight(plan.Landblock, room.X, room.Y) is { } h ? $"{h:0.0} (room {room.Z - h:+0.0;-0.0} m)" : "none")}; " +
                         $"{population.Actors.Values.Count(a => a.At.Cell == room.Cell && a.IsCreature)} creature(s)");
            foreach (var a in population.Actors.Values.Where(a => a.At.Cell >> 16 == plan.Landblock && a.IsCreature && OutdoorGrid.IsIndoor(a.At.Cell)).OrderBy(a => a.Id))
                Log.Info($"Dungeon diag 0x{plan.Landblock:X4}: {a.Name} at 0x{a.At.Cell:X8} ({a.At.X:0.0}, {a.At.Y:0.0}, {a.At.Z:0.0}), spawn 0x{a.SpawnAt.Cell:X8} ({a.SpawnAt.X:0.0}, {a.SpawnAt.Y:0.0}, {a.SpawnAt.Z:0.0})");
        }
        return made;
    }
}
