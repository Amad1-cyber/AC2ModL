// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Kingdoms against kingdoms (0.4.75, your "KvK permissions, territory, forts, rewards and persistence. every where there is a
/// territory of Kingdoms, restore the kingdoms implements" and "Restore Kingdom Shrines of level 10+ … Kingdom Skills. Unlocked
/// by earning Kingdom Points (KP) within your chosen faction (Order, Shadow, or Dominion) … Awe/Fear/Timidity (1,500 KP, group
/// fear), Refresh (1,650 KP, hourly health/vigor restore), and Call (2,000 KP, Order-only fellowship summon)").
/// <list type="bullet">
/// <item><b>Kingdom Points</b>: earned within the kingdom pledged to (<c>content/kingdoms.json</c>): creatures defeated, quests
/// handed in, territories taken and held, enemy kingdoms' members slain in a conflict zone. Each kingdom keeps its own.</item>
/// <item><b>Kingdom skills</b>: the 2002 game's own 45 (15 a kingdom: Awe, Refresh and Call of the Order; Fear, Reconstitute and
/// Oubliette of the Shadow; Timidity, Restoration and Rift of the Dominion; …), which its data marks as never raised by
/// experience. Each unlocks at its KP; a shrine of the kingdom grants the earned ones to its members of level
/// <see cref="ShrineLevel"/> and more, into the skills window. Kingsland works these itself: Awe, Fear and Timidity send every
/// creature within 20 m running home (a minute's recharge); Refresh, Restoration and Reconstitute restore a player's health and
/// vigor whole (an hour's recharge); Call brings a member of one's fellowship to one's side; Banish, Rift and Oubliette move an
/// enemy player where the fight rules allow it. The others work through the game data's own effects as other skills do.
/// Renouncing takes a kingdom's skills away (its KP wait for a return).</item>
/// <item><b>Shrines</b> (the kingdoms' implements): the 2002 world's 13 Kingdom Stones (11 of the Dominion, one each of the Order
/// and the Shadow), and shrines at the sites named in <c>content/kingdoms.json</c>; each pledges, teaches its doctrine
/// and grants its skills.</item>
/// <item><b>Forts</b>: a fort stone at the heart of every contested territory (<c>content/pvp.json</c>), drawn as the stone of
/// the kingdom that holds it, and a shrine of that kingdom for as long as it holds it. Only those of level 10 and more take or
/// hold a territory. Who holds what is kept across restarts (<c>kingdom-territories.json</c> beside the saves).</item>
/// </list>
/// <c>@kp</c>, <c>@kingdomskills</c>, <c>@forts</c>.
/// </summary>
internal sealed partial class GameServer
{
    private const ulong FirstShrine = 0x8140FA0000000000UL;
    private const float FearReach = 20, FearSeconds = 30, OublietteSeconds = 30;
    /// <summary>The skills Kingsland works itself (the others go through the game data's effects): their recharge in seconds.</summary>
    private static readonly Dictionary<uint, int> KingdomRecharge = new()
    {
        [0x21] = 60, [0x35] = 60, [0x1F] = 60,          // Awe, Fear, Timidity: group fear
        [0x2C] = 3600, [0x19] = 3600, [0x3A] = 3600,    // Refresh, Restoration, Reconstitute: hourly restore
        [0x23] = 600,                                   // Call (the Order's)
        [0x12] = 300, [0x1A] = 300, [0x37] = 300,       // Banish, Rift (the Dominion's), Oubliette (the Shadow's)
    };
    private static readonly HashSet<uint> SummoningSkills = [0x1B, 0x1E, 0x26, 0x27, 0x3B, 0x3C];

    private sealed record KingdomRung(string Name, uint Skill, uint Points);
    private sealed class KingdomRules
    {
        // ShrineLevel 10 again (2 December 2026, your "if the kingdoms was at 10 levels and up, re-enable it": the 2002 game says "You must be at least
        // level N to join a Kingdom"); it was lifted to 0 on 1 December 2026 (your "remove level cap on kingdom stones"). content/kingdoms.json "shrineLevel" sets it.
        public uint ShrineLevel = 10, KillLevelDivisor = 5, Quest = 10, Claim = 150, Hold = 10, KingdomKill = 40;
        public string[] ShrineTowns = [];
        public List<(string Kingdom, Placement At)> ShrineSites = [];
        public Dictionary<string, List<KingdomRung>> Ladders = new(StringComparer.OrdinalIgnoreCase);
    }
    private KingdomRules? _kingdomRules;
    private KingdomRules KingdomContent => _kingdomRules ??= LoadKingdomRules();
    private uint ShrineLevel => KingdomContent.ShrineLevel;

    /// <summary>The forts: contested territory name → its stone (an NPC-type object).</summary>
    private readonly Dictionary<string, WorldActor> _forts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Players held in an oubliette: until when, and where they go back to.</summary>
    private readonly Dictionary<ulong, (float Until, Placement Back)> _oubliettes = new();
    private float _nextHoldReward = -1;

    /// <summary>A kingdom skill's kingdom (the data's three runs of 15), or null.</summary>
    internal static string? KingdomOfSkill(uint skill) => skill switch
    {
        >= 0x11 and <= 0x1F => "Dominion", >= 0x20 and <= 0x2E => "Order of Dereth", >= 0x2F and <= 0x3D => "Shadow", _ => null
    };

    private KingdomRules LoadKingdomRules()
    {
        var rules = new KingdomRules();
        var path = Path.Combine(AppContext.BaseDirectory, "content", "kingdoms.json");
        try
        {
            if (!File.Exists(path)) { Log.Warn("Kingdoms: no content/kingdoms.json, so no kingdom skills are earned."); return rules; }
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            uint U(JsonElement e, string name, uint fallback) => e.TryGetProperty(name, out var v) && v.TryGetUInt32(out var n) ? n : fallback;
            rules.ShrineLevel = U(root, "shrineLevel", 10);
            if (root.TryGetProperty("shrineTowns", out var towns)) rules.ShrineTowns = towns.EnumerateArray().Select(t => t.GetString() ?? "").Where(t => t.Length > 0).ToArray();
            if (root.TryGetProperty("shrineSites", out var sites) && sites.ValueKind == JsonValueKind.Array)
                foreach (var site in sites.EnumerateArray())
                {
                    var name = site.ValueKind == JsonValueKind.Object && site.TryGetProperty("kingdom", out var k) && k.ValueKind == JsonValueKind.String
                        ? k.GetString() : null;
                    var kingdom = Kingdoms.FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (kingdom is not null && site.TryGetProperty("north", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetSingle(out var north) &&
                        site.TryGetProperty("east", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out var east) &&
                        FromMapCoordinates(north, east) is { } at)
                        rules.ShrineSites.Add((kingdom, at));
                    else Log.Warn($"Kingdoms: invalid shrine site for '{name}' (expected a kingdom and map coordinates).");
                }
            if (root.TryGetProperty("points", out var p))
            {
                rules.KillLevelDivisor = Math.Max(1, U(p, "killLevelDivisor", 5)); rules.Quest = U(p, "quest", 10); rules.Claim = U(p, "claim", 150);
                rules.Hold = U(p, "hold", 10); rules.KingdomKill = U(p, "kingdomKill", 40);
            }
            var skills = _world?.Population.Skills.Values.Where(s => KingdomOfSkill(s.Id) is not null).ToList() ?? [];
            if (root.TryGetProperty("ladders", out var ladders))
                foreach (var ladder in ladders.EnumerateObject())
                {
                    var kingdom = Kingdoms.FirstOrDefault(k => k.Equals(ladder.Name, StringComparison.OrdinalIgnoreCase));
                    if (kingdom is null) { Log.Warn($"Kingdoms: '{ladder.Name}' is not one of the kingdoms."); continue; }
                    var rungs = new List<KingdomRung>();
                    foreach (var row in ladder.Value.EnumerateArray())
                    {
                        var name = row.TryGetProperty("skill", out var s) ? s.GetString() ?? "" : "";
                        var skill = skills.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                        if (skill is null || KingdomOfSkill(skill.Id) != kingdom) { Log.Warn($"Kingdoms: the {kingdom} has no skill '{name}' in this game's data."); continue; }
                        rungs.Add(new KingdomRung(skill.Name, skill.Id, U(row, "kp", 1000)));
                    }
                    rules.Ladders[kingdom] = rungs.OrderBy(r => r.Points).ToList();
                }
            Log.Info($"Kingdoms: {string.Join(", ", rules.Ladders.Select(l => $"the {l.Key} {l.Value.Count} skills ({l.Value.FirstOrDefault()?.Points ?? 0}-{l.Value.LastOrDefault()?.Points ?? 0} KP)"))}; " +
                     $"shrines grant them {(rules.ShrineLevel > 0 ? $"from level {rules.ShrineLevel}" : "at any level")}.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        { Log.Warn($"Kingdoms: content/kingdoms.json could not be read ({ex.Message})."); }
        return rules;
    }

    private uint KingdomPointsOf(SavedCharacter who) => who.Kingdom.Length == 0 ? 0 : who.KingdomPoints.GetValueOrDefault(who.Kingdom);

    /// <summary>KP for the character's kingdom; each rung newly reached is told (a shrine grants it).</summary>
    private void AwardKingdomPoints(Connection? client, SavedCharacter who, uint points, string? why = null)
    {
        if (who.Kingdom.Length == 0 || points == 0) return;
        var before = who.KingdomPoints.GetValueOrDefault(who.Kingdom);
        var after = before + points;
        who.KingdomPoints[who.Kingdom] = after;
        if (client is null) return;
        if (why is not null) client.Send(Script2002.Chat($"+{points} Kingdom Points ({why}): {after:N0} KP with the {who.Kingdom}.", 8));
        foreach (var rung in KingdomContent.Ladders.GetValueOrDefault(who.Kingdom, []).Where(r => r.Points > before && r.Points <= after))
            client.Send(Script2002.Chat($"You have earned {rung.Name} of the {who.Kingdom} ({rung.Points:N0} KP): a shrine of your kingdom grants it" +
                                        $"{(who.Level < ShrineLevel ? $" once you are level {ShrineLevel}" : "")}.", 8));
    }

    /// <summary>Renouncing: the kingdom's skills go (its KP stay for a return).</summary>
    private void TakeKingdomSkills(Connection client, SavedCharacter who, string kingdom)
    {
        var gone = who.Skills.Keys.Where(id => KingdomOfSkill(id) == kingdom).ToList();
        foreach (var id in gone) { who.Skills.Remove(id); who.SkillExperience.Remove(id); who.SkillCooldowns.Remove(id); }
        if (gone.Count > 0) { SendSkills(client); client.Send(Script2002.Chat($"The {kingdom}'s skills leave you ({gone.Count}). Your {who.KingdomPoints.GetValueOrDefault(kingdom):N0} KP with it wait for your return.", 8)); }
    }

    // ---- shrines and forts -------------------------------------------------------------------------------------------------

    /// <summary>Each kingdom's own stone in the 2002 data (its look, its words), the model of every shrine of it.</summary>
    private Dictionary<string, WorldActor> KingdomStoneModels() => FindKingdomStones()
        .Where(s => s.Item1.Id >> 40 != FirstShrine >> 40).GroupBy(s => s.Item2).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Item1.Id).First().Item1);

    private WorldActor ShrineFrom(WorldActor model, ulong id, Placement at, string name) => new()
    {
        Id = id, Entity = model.Entity, Visual = model.Visual, Type = model.Type, Name = name, NpcVisual = model.NpcVisual,
        At = at, SpawnAt = at, Scale = model.Scale, Orientation = [1, 0, 0, 0], Description = model.Description,
        NpcSourceEntity = model.NpcSourceEntity != 0 ? model.NpcSourceEntity : model.Entity, NpcOrigin = "Kingsland's kingdom shrine", NpcRole = "shrine",
    };

    /// <summary>At start-up: the configured shrines and the forts' stones.</summary>
    private void PlaceKingdomShrines()
    {
        if (_world is null) return;
        var population = _world.Population;
        LoadTerritories();
        var models = KingdomStoneModels();
        if (models.Count == 0) { Log.Warn("Kingdoms: the 2002 data's Kingdom Stones are not placed: no shrines or forts."); return; }
        var stones = FindKingdomStones();
        var placed = 0; var n = 0;
        foreach (var (kingdom, at) in KingdomContent.ShrineSites)
        {
            var id = FirstShrine | (uint)n++;
            if (!models.TryGetValue(kingdom, out var model)) continue;
            if (population.Surfaces.OpenLand(at.Cell, at.X, at.Y) is not { } spot)
            {
                var (north, east) = MapCoordinates(at);
                Log.Warn($"Kingdoms: no open ground for the {kingdom} shrine at {FormatMapCoordinates(north, east)}.");
                continue;
            }
            var shrine = ShrineFrom(model, id, spot, $"Shrine of the {kingdom}");
            population.Add(shrine); placed++;

            // The temporary gathering stones served factions whose original world placements were missing.
            foreach (var (stone, _) in stones.Where(s => s.Item2 == kingdom && s.Item1.NpcOrigin.StartsWith("authored gathering", StringComparison.Ordinal)))
                population.Remove(stone.Id);
        }
        foreach (var townName in KingdomContent.ShrineTowns)
        {
            if (Events.Towns.FirstOrDefault(t => t.Name.Equals(townName, StringComparison.OrdinalIgnoreCase)) is not { } town) continue;
            var heart = new Placement(town.Cell, town.X, town.Y, town.Z, 0);
            var side = 0;
            foreach (var kingdom in Kingdoms)
            {
                if (!models.TryGetValue(kingdom, out var model)) continue;
                if (stones.Any(s => s.Item2 == kingdom && population.Actors.ContainsKey(s.Item1.Id) &&
                    WorldPopulation.Distance(s.Item1.At, heart) is var d && float.IsFinite(d) && d <= 400)) continue;
                // A circle of shrines 30 m from the town's heart, toward the north-east, east and south-east.
                var angle = (side++ - 1) * MathF.PI / 4;
                var (cell, x, y) = OutdoorGrid.Offset(town.Cell, town.X, town.Y, 30 * MathF.Cos(angle), 30 * MathF.Sin(angle));
                if ((population.Surfaces.OpenLand(cell, x, y) ?? population.Surfaces.Ground(new Placement(cell, x, y, town.Z, 0))) is not { } spot) continue;
                var shrine = ShrineFrom(model, FirstShrine | (uint)n++, spot, $"Shrine of the {kingdom}");
                if (population.Actors.ContainsKey(shrine.Id)) continue;
                population.Add(shrine); placed++;
            }
        }
        // A fort's stone at the heart of each contested territory, as its holder's.
        foreach (var zone in Pvp.ConflictZones.Where(z => z.Contested))
        {
            var middle = new Placement(zone.Cell, zone.X, zone.Y, zone.Z, 0);
            if ((population.Surfaces.OpenLand(zone.Cell, zone.X, zone.Y) ?? population.Surfaces.NearestGround(middle)) is not { } spot) continue;
            var holder = _territories.GetValueOrDefault(zone.Name)?.Holder ?? "";
            var model = models.GetValueOrDefault(holder) ?? models.Values.First();
            var fort = ShrineFrom(model, FirstShrine | 0x1000u | (uint)_forts.Count, spot, $"Fort Stone of {zone.Name}");
            DressFort(fort, zone.Name, holder, models);
            population.Add(fort); _forts[zone.Name] = fort;
        }
        _kingdomStones = null; // found again, with the shrines and the held forts
        var all = FindKingdomStones();
        Log.Info($"Kingdom shrines: {placed} placed, {_forts.Count} fort stone(s) ({string.Join(", ", _forts.Select(f => $"{f.Key}: {(_territories.GetValueOrDefault(f.Key)?.Holder is { Length: > 0 } h ? $"the {h}" : "unclaimed")}"))}); " +
                 $"{all.Count} places to pledge ({string.Join(", ", Kingdoms.Select(k => $"{k} {all.Count(s => s.Item2 == k)}"))}).");
    }

    /// <summary>A fort's stone dressed as its holder's: that kingdom's look and words (a shrine of it), or unclaimed.</summary>
    private void DressFort(WorldActor fort, string zone, string holder, Dictionary<string, WorldActor> models)
    {
        var model = models.GetValueOrDefault(holder) ?? models.Values.First();
        fort.Entity = model.Entity; fort.Visual = model.Visual; fort.NpcVisual = model.NpcVisual; fort.NativeName = null;
        fort.NpcSourceEntity = model.NpcSourceEntity != 0 ? model.NpcSourceEntity : model.Entity;
        fort.Name = holder.Length > 0 ? $"Fort Stone of {zone} ({holder})" : $"Fort Stone of {zone}";
        fort.Description = holder.Length > 0
            ? $"{zone} is held by the {holder}. {model.Description}"
            : $"No kingdom holds {zone}. {(KingdomContent.ShrineLevel > 0 ? $"Those of level {KingdomContent.ShrineLevel} and more of one kingdom" : "Members of one kingdom")} who hold it alone for a minute take it, and this stone becomes their shrine.";
    }

    /// <summary>A territory changed hands: its fort's stone is drawn again as the new holder's.</summary>
    private void RedressFort(string zone, string holder)
    {
        if (!_forts.TryGetValue(zone, out var fort)) return;
        _kingdomStones = null;
        DressFort(fort, zone, holder, KingdomStoneModels());
        foreach (var observer in _clients.Values.Where(c => c.Visible.Contains(fort.Id)))
            observer.Send(DestroyObject(fort.Id, fort.Instance));
        fort.Instance++; if (fort.Instance == 0) fort.Instance = 1;
        _kingdomStones = null;
        foreach (var observer in _clients.Values.Where(c => c.Visible.Contains(fort.Id)))
            observer.Send(fort.Create());
    }

    /// <summary>A double-click on a kingdom's stone, shrine or fort: its doctrine, and its skills for its members. False when not one.</summary>
    private bool UseKingdomShrine(Connection client, SavedCharacter who, WorldActor stone)
    {
        var known = KingdomStones.FirstOrDefault(s => s.Stone.Id == stone.Id);
        if (known.Stone is null)
        {
            if (!_forts.ContainsValue(stone)) return false;
            client.Send(Script2002.Chat($"{stone.Name}: {stone.Description}", 8));
            return true;
        }
        var kingdom = known.Kingdom;
        void Tell(string text) => client.Send(Script2002.Chat(text, 8));
        if (who.Kingdom.Length == 0 && who.Level < ShrineLevel)
        { Tell($"{stone.Name}: {stone.Description} You must be at least level {ShrineLevel} to join a Kingdom."); return true; }
        if (who.Kingdom.Length == 0)
        { Tell($"{stone.Name}: {stone.Description} Say @pledge here to join the {kingdom}: you earn Kingdom Points with it from then on, and {(ShrineLevel > 0 ? $"from level {ShrineLevel} " : "")}its shrines grant its skills (@kingdomskills)."); return true; }
        if (!who.Kingdom.Equals(kingdom, StringComparison.OrdinalIgnoreCase))
        { Tell($"{stone.Name} speaks for the {kingdom}; you are pledged to the {who.Kingdom}. Its shrines are yours to use (@kingdom says where)."); return true; }
        var points = KingdomPointsOf(who);
        if (who.Level < ShrineLevel)
        { Tell($"The shrine of the {kingdom} answers its members of level {ShrineLevel} and more. You have {points:N0} KP; come back at level {ShrineLevel}."); return true; }
        var ladder = KingdomContent.Ladders.GetValueOrDefault(kingdom, []);
        var granted = new List<string>();
        foreach (var rung in ladder.Where(r => r.Points <= points && !who.Skills.ContainsKey(r.Skill)))
        {
            who.Skills[rung.Skill] = 1; who.SkillExperience[rung.Skill] = 0;
            granted.Add(rung.Name);
        }
        if (granted.Count > 0)
        {
            _characters.Save();
            SendSkills(client);
            var visual = Appearance.Find(who.Species, who.Sex)?.Visual ?? 0;
            if (_world?.Population.Animations.Supports(visual, client.CombatMode, 0x41000116) == true)
                BroadcastPlayer(client, Behavior(who.Id, who.Instance, ++client.BehaviorStamp, 0x41000116)); // a bow to the shrine
            BroadcastPlayer(client, CelebrationFx(who, client, LevelUpEffect));
            Tell($"The shrine of the {kingdom} grants you {string.Join(", ", granted)}: drag them from your skills window onto the quickslot bar to use them.");
            Log.Info($"{who.Name} was granted {string.Join(", ", granted)} of the {kingdom} ({points} KP).");
        }
        var next = ladder.FirstOrDefault(r => r.Points > points);
        Tell($"You have {points:N0} Kingdom Points with the {kingdom}; {ladder.Count(r => who.Skills.ContainsKey(r.Skill))} of its {ladder.Count} skills are yours" +
             (next is null ? "." : $"; next: {next.Name} at {next.Points:N0} KP.") + " @kingdomskills lists them.");
        return true;
    }

    private static RawMessage CelebrationFx(SavedCharacter who, Connection client, uint effect) => DoFx(who.Id, who.Instance, ++client.BehaviorStamp, effect, true);

    // ---- territories kept ----------------------------------------------------------------------------------------------

    private string TerritoriesPath => Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, "kingdom-territories.json");

    private sealed record SavedTerritory(string Holder, DateTimeOffset Since);

    private void LoadTerritories()
    {
        try
        {
            if (!File.Exists(TerritoriesPath)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, SavedTerritory>>(File.ReadAllText(TerritoriesPath)) ?? new();
            foreach (var (zone, held) in saved)
                if (Pvp.ConflictZones.Any(z => z.Contested && z.Name.Equals(zone, StringComparison.OrdinalIgnoreCase)) && Kingdoms.Contains(held.Holder))
                    _territories[zone] = new Territory { Holder = held.Holder };
            Log.Info($"Territories kept: {string.Join(", ", _territories.Where(t => t.Value.Holder.Length > 0).Select(t => $"{t.Key} (the {t.Value.Holder})"))}.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { Log.Warn($"Territories: kingdom-territories.json could not be read ({ex.Message}); every territory starts unclaimed."); }
    }

    private void SaveTerritories()
    {
        try
        {
            var held = _territories.Where(t => t.Value.Holder.Length > 0).ToDictionary(t => t.Key, t => new SavedTerritory(t.Value.Holder, DateTimeOffset.UtcNow));
            var temporary = TerritoriesPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(held, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, TerritoriesPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Territories could not be saved: {ex.Message}"); }
    }

    /// <summary>Every tick: the holders' KP every ten minutes, and players let out of an oubliette.</summary>
    private void TickKingdoms(float elapsed)
    {
        foreach (var (id, held) in _oubliettes.Where(o => elapsed >= o.Value.Until).ToList())
        {
            _oubliettes.Remove(id);
            if (_clients.Values.FirstOrDefault(c => c.Playing?.Id == id) is { Playing.Health: > 0 } freed)
            { Relocate(freed, held.Back); freed.Send(Script2002.Chat("The oubliette lets you go.", 8)); }
        }
        if (_nextHoldReward < 0) { _nextHoldReward = elapsed + 600; return; }
        if (elapsed < _nextHoldReward) return;
        _nextHoldReward = elapsed + 600;
        var any = false;
        foreach (var (zone, territory) in _territories.Where(t => t.Value.Holder.Length > 0))
            foreach (var member in _clients.Values.Where(c => c.SceneReady && c.Playing is { } p && p.Kingdom.Equals(territory.Holder, StringComparison.OrdinalIgnoreCase)))
            { AwardKingdomPoints(member, member.Playing!, KingdomContent.Hold, $"your kingdom holds {zone}"); any = true; }
        if (any) _characters.Save();
    }

    // ---- the skills at work --------------------------------------------------------------------------------------------

    /// <summary>
    /// A kingdom skill used (the skill request): null when it is not one, or is one the game data's own effects work (the caller
    /// goes on); true when Kingsland worked it (vigor is spent); false when it could not be used (said why).
    /// </summary>
    private bool? UseKingdomSkill(Connection client, SavedCharacter who, SkillDefinition skill, ulong target)
    {
        if (KingdomOfSkill(skill.Id) is not { } kingdom) return null;
        void Tell(string text) => client.Send(Script2002.Chat(text, 8));
        if (!who.Kingdom.Equals(kingdom, StringComparison.OrdinalIgnoreCase)) { Tell($"Only the {kingdom}'s own may use {skill.Name}."); return false; }
        if (SummoningSkills.Contains(skill.Id)) { Tell($"{skill.Name} summons allies, which Kingsland does not yet have: it is yours, but cannot be used yet."); return false; }
        if (!KingdomRecharge.TryGetValue(skill.Id, out var recharge)) return null; // the game data's own effects (UseEffectSkill / Attack)
        var here = Position(who);
        Connection? PlayerTarget() => _clients.Values.FirstOrDefault(c => c.Playing?.Id == target && c.SceneReady && c.Playing.Health > 0);
        bool done;
        switch (skill.Id)
        {
            case 0x21 or 0x35 or 0x1F: // Awe, Fear, Timidity: every creature near runs home (not a dungeon's warden)
            {
                var scared = _world!.Population.Actors.Values.Where(a => a.IsCreature && a.Health > 0 && a.WardenOf is null &&
                    WorldPopulation.Distance(here, a.At) is var d && float.IsFinite(d) && d <= FearReach).ToList();
                if (scared.Count == 0) { Tell($"No creature within {FearReach:0} m to drive off with {skill.Name}."); return false; }
                foreach (var creature in scared)
                {
                    GiveUp(creature, Elapsed);
                    creature.NextAggroCheck = Elapsed + FearSeconds; creature.NextAttack = Elapsed + 0.5f;
                    if (client.Target == creature.Id) client.Attacking = false;
                }
                Tell($"{skill.Name}! {(scared.Count == 1 ? $"The {scared[0].Name} runs" : $"{scared.Count} creatures run")} home in {(skill.Id == 0x21 ? "awe" : skill.Id == 0x35 ? "fear" : "dread")}, and will not turn on anyone for {FearSeconds:0} seconds.");
                done = true; break;
            }
            case 0x2C or 0x19 or 0x3A: // Refresh, Restoration, Reconstitute: health and vigor restored whole
            {
                var other = PlayerTarget();
                var mended = other?.Playing is { } p && WorldPopulation.Distance(here, Position(p)) <= Math.Max(20, skill.Range) ? other : client;
                var body = mended.Playing!;
                body.Health = body.HealthCap; body.Vigor = body.VigorCap;
                Script2002.SendVitals(mended, body);
                if (mended != client) { mended.Send(Script2002.Chat($"{who.Name}'s {skill.Name} restores your health and vigor.", 8)); Tell($"{skill.Name} restores {body.Name}'s health and vigor."); }
                else Tell($"{skill.Name} restores your health and vigor. It recharges in an hour.");
                BroadcastPlayer(mended, DoFx(body.Id, body.Instance, ++mended.BehaviorStamp, LevelUpEffect, true));
                done = true; break;
            }
            case 0x23: // Call: a member of one's fellowship brought to one's side
            {
                if (client.Fellowship is not { } group || group.Members.Count < 2) { Tell("Call brings a member of your fellowship to you: you have no fellows."); return false; }
                var fellows = group.Members.Where(m => m != client && m.SceneReady && m.Playing is { Health: > 0 }).ToList();
                var called = fellows.FirstOrDefault(m => m.Playing!.Id == target) ?? (fellows.Count == 1 ? fellows[0] : null);
                if (called is null) { Tell("Select the fellow to call (several are in your fellowship)."); return false; }
                if (InCombat(called, called.Playing!)) { Tell($"{called.Playing!.Name} is fighting and cannot answer the call."); return false; }
                var (cell, x, y) = OutdoorGrid.IsOutdoor(here.Cell) ? OutdoorGrid.Offset(here.Cell, here.X, here.Y, 1.5f, 0) : (here.Cell, here.X + 1, here.Y);
                var beside = new Placement(cell, x, y, here.Z, here.Heading);
                Relocate(called, _world!.Population.Surfaces.NearestGround(beside) ?? beside);
                called.Send(Script2002.Chat($"{who.Name} calls you to their side.", 8));
                Tell($"You call {called.Playing!.Name} to your side.");
                done = true; break;
            }
            default: // Banish, Rift, Oubliette: an enemy player, where the fight rules let one be attacked
            {
                if (PlayerTarget() is not { Playing: { } foe } foeClient || foeClient == client) { Tell($"Select an enemy player for {skill.Name}."); return false; }
                var there = Position(foe);
                if (Pvp.WhyNot((who.Name, who.Kingdom, here.Cell, here.X, here.Y), (foe.Name, foe.Kingdom, there.Cell, there.X, there.Y)) is { } why) { Tell(why); return false; }
                if (WorldPopulation.Distance(here, there) > Math.Max(20, skill.Range)) { Tell($"{foe.Name} is out of range."); return false; }
                if (skill.Id == 0x12) // Banish: to their lifestone
                {
                    var home = foe.Binding ?? Appearance.Find(foe.Species, foe.Sex)!.Start;
                    Relocate(foeClient, home); foeClient.Send(Script2002.Chat($"{who.Name} banishes you to your lifestone.", 8)); Tell($"You banish {foe.Name}.");
                }
                else if (skill.Id == 0x1A) // Rift: to the caster
                {
                    var (cell, x, y) = OutdoorGrid.IsOutdoor(here.Cell) ? OutdoorGrid.Offset(here.Cell, here.X, here.Y, 2f, 0) : (here.Cell, here.X + 1.5f, here.Y);
                    var beside = new Placement(cell, x, y, here.Z, here.Heading);
                    Relocate(foeClient, _world!.Population.Surfaces.NearestGround(beside) ?? beside);
                    foeClient.Send(Script2002.Chat($"{who.Name}'s Rift pulls you to them!", 8)); Tell($"Your Rift pulls {foe.Name} to you.");
                }
                else // Oubliette: held at the Shadow's stone for half a minute, then back
                {
                    var cell = KingdomStones.Where(s => s.Kingdom == "Shadow").Select(s => s.Stone.At).FirstOrDefault();
                    if (cell is null) { Tell("The oubliette has no place in this world."); return false; }
                    _oubliettes[foe.Id] = (Elapsed + OublietteSeconds, there);
                    Relocate(foeClient, _world!.Population.Surfaces.NearestGround(cell with { X = cell.X + 2 }) ?? cell);
                    foeClient.Send(Script2002.Chat($"{who.Name} casts you into an oubliette for {OublietteSeconds:0} seconds.", 8)); Tell($"{foe.Name} is cast into the oubliette.");
                }
                done = true; break;
            }
        }
        if (!done) return false;
        who.SkillCooldowns[skill.Id] = DateTimeOffset.UtcNow.AddSeconds(recharge);
        SendSkillInfo(client, skill.Id);
        var look = Appearance.Find(who.Species, who.Sex)?.Visual ?? 0;
        if (skill.Behavior != 0 && _world?.Population.Animations.Supports(look, client.CombatMode, skill.Behavior) == true)
            BroadcastPlayer(client, Behavior(who.Id, who.Instance, ++client.BehaviorStamp, skill.Behavior));
        Log.Info($"{who.Name} used {skill.Name} of the {kingdom}.");
        return true;
    }

    // ---- commands ------------------------------------------------------------------------------------------------------

    private bool HandleKingdomSkillCommand(Connection client, string text)
    {
        if (client.Playing is not { } who) return false;
        var command = text.Trim();
        void Tell(string line) => client.Send(Script2002.Chat(line, 8));
        // Test aid (--dev): @message TEXT opens the game's own message window with the text (the 1.0.00 list's native speech windows).
        if (DevFor(client) && command.StartsWith("@message ", StringComparison.OrdinalIgnoreCase))
        { client.Send(Script2002.MessageWindow(command[9..].Trim())); return true; }
        // @windows off|on (build 200): whether quest offers, rewards and signs also open the game's own message window.
        if (command.StartsWith("@windows", StringComparison.OrdinalIgnoreCase))
        {
            var word = command[8..].Trim().ToLowerInvariant();
            if (word is "off" or "on") { who.NoMessageWindows = word == "off"; _characters.Save(); }
            Tell(who.NoMessageWindows
                ? "Quest offers, rewards and signs are told in chat only. @windows on shows them in the game's message window too."
                : "Quest offers, rewards and signs open the game's message window as well as chat. @windows off keeps them to chat.");
            return true;
        }
        // Test aid (--dev): @holdnow brings the holders' next Kingdom Points (every ten minutes) to the next tick (build 200).
        if (DevFor(client) && command.Equals("@holdnow", StringComparison.OrdinalIgnoreCase))
        { _nextHoldReward = 0.001f; Tell("The holders' next Kingdom Points come at the next tick (development aid)."); return true; }
        // Test aid (--dev): @kpgive N adds N Kingdom Points with the kingdom pledged to.
        if (DevFor(client) && command.StartsWith("@kpgive ", StringComparison.OrdinalIgnoreCase) && uint.TryParse(command[8..].Trim(), out var given))
        { AwardKingdomPoints(client, who, given, "development aid"); _characters.Save(); return true; }
        if (command.Equals("@kp", StringComparison.OrdinalIgnoreCase))
        {
            if (who.Kingdom.Length == 0) { Tell($"You are pledged to no kingdom: pledge at a kingdom's stone or shrine (@pledge) to earn Kingdom Points.{(who.KingdomPoints.Count > 0 ? $" Kept: {string.Join(", ", who.KingdomPoints.Select(k => $"{k.Value:N0} with the {k.Key}"))}." : "")}"); return true; }
            var ladder = KingdomContent.Ladders.GetValueOrDefault(who.Kingdom, []);
            var points = KingdomPointsOf(who);
            var next = ladder.FirstOrDefault(r => r.Points > points);
            var waiting = ladder.Where(r => r.Points <= points && !who.Skills.ContainsKey(r.Skill)).Select(r => r.Name).ToList();
            var c = KingdomContent;
            Tell($"{points:N0} Kingdom Points with the {who.Kingdom}. {(next is null ? "Every skill of your kingdom is earned." : $"Next: {next.Name} at {next.Points:N0} KP.")}" +
                 (waiting.Count > 0 ? $" Earned, waiting at a shrine{(who.Level < ShrineLevel ? $" (from level {ShrineLevel})" : "")}: {string.Join(", ", waiting)}." : "") +
                 $" KP come from creatures defeated (their level / {c.KillLevelDivisor}), quests ({c.Quest}), territories taken ({c.Claim}) and held ({c.Hold} every 10 minutes), and enemy kingdoms' members slain in a conflict zone ({c.KingdomKill}).");
            return true;
        }
        if (command.Equals("@kingdomskills", StringComparison.OrdinalIgnoreCase))
        {
            var kingdom = who.Kingdom.Length > 0 ? who.Kingdom : Kingdoms[0];
            var ladder = KingdomContent.Ladders.GetValueOrDefault(kingdom, []);
            var points = who.KingdomPoints.GetValueOrDefault(kingdom);
            Tell($"The {kingdom}'s skills{(who.Kingdom.Length == 0 ? " (pledge to see your own kingdom's)" : "")}, by Kingdom Points (you have {points:N0}):");
            Tell(string.Join("; ", ladder.Select(r => $"{r.Name} {r.Points:N0}{(who.Skills.ContainsKey(r.Skill) ? " (yours)" : points >= r.Points ? " (earned: visit a shrine)" : "")}")) + ".");
            return true;
        }
        if (command.Equals("@forts", StringComparison.OrdinalIgnoreCase))
        {
            if (_forts.Count == 0) { Tell("There are no forts in this world."); return true; }
            var at = Position(who);
            foreach (var (zone, fort) in _forts)
            {
                var d = WorldPopulation.Distance(at, fort.At);
                var holder = _territories.GetValueOrDefault(zone)?.Holder ?? "";
                Tell($"{zone}: {(holder.Length > 0 ? $"held by the {holder}" : "unclaimed")}; its fort stone {(float.IsFinite(d) ? d >= 1000 ? $"{d / 1000:0.0} km away" : $"{d:0} m away" : "in another land")}. " +
                     $"{(ShrineLevel > 0 ? $"Those of level {ShrineLevel} and more of one kingdom" : "Members of one kingdom")} who hold it alone for {Pvp.ClaimSeconds:0} s take it; its holders earn {KingdomContent.Hold} KP every 10 minutes.");
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// <c>@tp kingdom</c> and <c>@goto kingdom</c> (1 December 2026, your "teleport to kingdom statues"): to a kingdom's stone, shrine or
    /// fort stone (the places to pledge, <c>@kingdom</c>), where the 13 stones of the 2002 world are all just "Kingdom Stone".
    /// <c>@tp kingdom</c> goes to the nearest of any kingdom; <c>@tp kingdom Dominion</c> (or Order, Shadow) to the nearest of that
    /// one; <c>@tp kingdom Dominion 3</c> to its third (numbered in the order <c>list</c> gives them); <c>@tp kingdom list</c> (or
    /// <c>@tp kingdom Shadow list</c>) tells them all with where they stand. "statues" is taken as "kingdom"; the words "stone",
    /// "statue", "shrine", "fort", "of" and "the" between are ignored. False when the words are not these (the caller goes on).
    /// </summary>
    private bool TeleportToKingdomStone(Connection client, SavedCharacter character, string wanted)
    {
        var words = wanted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words[0].ToLowerInvariant() is not ("kingdom" or "kingdoms" or "statue" or "statues")) return false;
        string? kingdom = null; var number = 0; var list = false;
        foreach (var word in words.Skip(1))
        {
            var w = word.ToLowerInvariant();
            if (w is "stone" or "stones" or "statue" or "statues" or "shrine" or "shrines" or "fort" or "forts" or "of" or "the" or "kingdom" or "kingdoms") continue;
            if (w is "list" or "all") { list = true; continue; }
            if (int.TryParse(w, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) { number = n; continue; }
            var match = Kingdoms.FirstOrDefault(k => k.StartsWith(w, StringComparison.OrdinalIgnoreCase) || k.Split(' ')[0].StartsWith(w, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            { client.Send(Script2002.Chat($"No kingdom is called \"{word}\": use {string.Join(", ", Kingdoms.Select(k => k.Split(' ')[0]))} (@tp kingdom list tells where their stones stand).")); return true; }
            kingdom = match;
        }
        var from = Position(character);
        // Each kingdom's places in a steady order (by identity), numbered from 1: stones, shrines, and the forts held by it.
        var byKingdom = Kingdoms.ToDictionary(k => k, k => KingdomStones.Where(s => s.Kingdom == k).Select(s => s.Stone).OrderBy(a => a.Id).ToList());
        string Where(WorldActor stone)
        {
            var distance = WorldPopulation.Distance(from, stone.At);
            var far = float.IsFinite(distance) ? distance >= 1000 ? $"{distance / 1000:0.0} km" : $"{distance:0} m" : "another land";
            var map = OutdoorGrid.IsOutdoor(stone.At.Cell) && MapCoordinates(stone.At) is var (n, e) ? FormatMapCoordinates(n, e) : "indoors";
            return $"{map}, {far}";
        }
        if (list)
        {
            foreach (var k in kingdom is null ? Kingdoms : [kingdom])
            {
                var places = byKingdom[k];
                if (places.Count == 0) { client.Send(Script2002.Chat($"The {k}: no stone in this world.", 8)); continue; }
                client.Send(Script2002.Chat($"The {k} ({places.Count}): @tp kingdom {k.Split(' ')[0]} NUMBER", 8));
                for (var i = 0; i < places.Count; i += 3)
                    client.Send(Script2002.Chat(string.Join("; ", places.Skip(i).Take(3).Select((p, j) => $"{i + j + 1}. {p.Name} ({Where(p)})")), 8));
            }
            return true;
        }
        var pool = (kingdom is null ? Kingdoms : [kingdom]).SelectMany(k => byKingdom[k].Select((p, i) => (Stone: p, Kingdom: k, Number: i + 1))).ToList();
        if (pool.Count == 0) { client.Send(Script2002.Chat("No kingdom stone is in this world.")); return true; }
        (WorldActor Stone, string Kingdom, int Number) chosen;
        if (number > 0)
        {
            if (kingdom is null) { client.Send(Script2002.Chat("Say which kingdom's stone: @tp kingdom Dominion 3 (@tp kingdom list numbers them).")); return true; }
            if (number > pool.Count) { client.Send(Script2002.Chat($"The {kingdom} has {pool.Count} place{(pool.Count == 1 ? "" : "s")} to pledge: choose 1 to {pool.Count} (@tp kingdom {kingdom.Split(' ')[0]} list).")); return true; }
            chosen = pool[number - 1];
        }
        else
            chosen = pool.OrderBy(p => WorldPopulation.Distance(from, p.Stone.At) is var d && float.IsFinite(d) ? d : float.MaxValue).ThenBy(p => p.Stone.Id).First();
        var stone = chosen.Stone;
        var beside = OutdoorGrid.IsOutdoor(stone.At.Cell)
            ? OutdoorGrid.Offset(stone.At.Cell, stone.At.X, stone.At.Y, -2, 0) is var (cell, x, y) ? new Placement(cell, x, y, stone.At.Z, 64) : stone.At
            : stone.At with { X = stone.At.X - 1.5f, Heading = 64 };
        var landed = _world!.Population.Surfaces.NearestGround(beside) ?? beside;
        Relocate(client, landed);
        var shortName = chosen.Kingdom.Split(' ')[0];
        RememberPlace(character, $"kingdom {shortName} {chosen.Number}", $"{stone.Name} ({shortName} {chosen.Number})", landed);
        client.Send(Script2002.Chat($"You teleport to {stone.Name}: the {chosen.Kingdom}'s place {chosen.Number} of {byKingdom[chosen.Kingdom].Count}" +
            $"{(kingdom is null ? $" (the nearest of {pool.Count}; @tp kingdom list tells them all)" : "")}.", 8));
        return true;
    }
}
