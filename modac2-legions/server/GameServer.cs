// Handshake flow adapted from AC2RE (https://github.com/tfarley/AC2RE), MIT License, Copyright (c) 2022 tfarley.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer : IDisposable
{
    private const int MaxClients = 32;
    private const float IdleTimeoutSeconds = 60;

    private readonly object _gate = new();
    private readonly Dictionary<ushort, Connection> _clients = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Socket _logonSocket;
    private readonly Socket _gameSocket;
    private readonly CharacterStore _characters;
    private readonly WorldData? _world;
    private readonly string _worldName;
    private readonly bool _verbose;
    private readonly bool _devCommands;
    private ushort _nextId;
    private bool _positionsChanged;
    private float _nextPositionSave;
    private float _nextSaveWarning;

    private const float PositionSaveSeconds = 5;

    /// <summary>
    /// Whether moves faster than anyone can run are refused (the player is put back) or only logged (<c>--movecheck log</c>).
    /// See <see cref="MovementTracker"/>.
    /// </summary>
    public bool RefuseFastMoves { get; init; } = true;

    /// <summary>
    /// The public address players reach this world at (<c>--address</c>; the background host gives www.mod-ac2.net). The game is
    /// told it on arrival (0.4.55, your "let the app show what server it connects to: www.mod-ac2.net, for the game"). None on
    /// a server run for tests.
    /// </summary>
    public string? PublicAddress { get; init; }

    /// <summary>
    /// How long (seconds) the game's loading screen stays up before the character list (0.4.66, your "when the game is loading
    /// after the Fallen Kings splash screen, show a title "Kingsland" a custom public server "made by: A.S / O.C" and then let the
    /// characters of the player appear in the next page"). A Remastery copy writes that title page on the loading screen
    /// (Remaster's options step); on a local world the screen was gone in a tenth of a second. The background host gives
    /// <c>--title-seconds</c>; 0 (tests, and anyone who starts the server by hand) sends the list at once.
    /// </summary>
    public float TitleSeconds { get; init; }

    /// <summary>"0.4.55 build 82": this server's version and build count, as the launcher and the site write them.</summary>
    internal static string VersionLine { get; } = (System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(GameServer).Assembly)?.InformationalVersion ?? "").Replace("+build.", " build ");

    /// <summary>The world clock at this server's start: how far into its day the world was (see <see cref="WorldClock"/>).</summary>
    private double _clockStart = WorldClock.StartAt(DateTimeOffset.UtcNow);

    /// <summary>The server time the game is sent (each packet's time sync, and times in messages): the world clock.</summary>
    private double WireTime => _clockStart + _clock.Elapsed.TotalSeconds;

    /// <summary>Logins arrive on <paramref name="port"/>; connected traffic uses port + 1.</summary>
    public GameServer(IPAddress address, int port, string worldName, CharacterStore characters, WorldData? world, bool verbose,
        bool devCommands = false, string? editorRuntime = null, string? worldCraft = null)
    {
        _devCommands = devCommands;
        _characters = characters;
        _world = world;
        _craftRuntime = editorRuntime ?? Path.Combine(AppContext.BaseDirectory, "editor-runtime");
        _craftPath = Path.GetFullPath(worldCraft ?? Path.Combine(AppContext.BaseDirectory, "content", "world-craft.json"));
        // Every item sent carries its icon, looked up by its definition when the item in hand has none (see Script2002.IconOf).
        if (world is not null) Script2002.IconFor = entity => world.Population.ItemTemplates.TryGetValue(entity, out var template) ? template.Icon : 0;
        if (world is not null) ItemPackages.Use(world.GameDirectory); // items are sent with their script class and base weenie, as AC2RE's world does (Script2002.Item)
        _worldName = worldName;
        _verbose = verbose;
        _logonSocket = Bind(address, port);
        _gameSocket = Bind(address, port + 1);
        // World events and the storyline (content/events.json) are read now, not at the first tick, so the start-up log
        // always says what was loaded, however soon the server is stopped again.
        _ = Events;
        // Kingsland's NPCs at work: hunts (with stand-ins), the vendors' stock, greetings (content/npc-life.json).
        ActivateNpcs();
        ActivateLiveWorld(); // the content updates' quests, equipment and balancing (LiveWorldGameplay.cs)
        ActivateDeathSigils();
        ActivateConsumables();
        ActivateKitIcons(); // the cloth hat's helm icon (StartingKitGameplay.cs)
        _ = Trophies; // the recipes' creature trophies, said in the start-up log (TrophyGameplay.cs)
        ActivateHolyArms(); // the armsmonger at Arwic (content/holy-arms.json), after the shared stock above, so his is his alone
        ActivateArmoury(); // Kingsland's armoury: metal swords and shields, hauberks, headgear, the fifty sets (ArmouryGameplay.cs)
        ActivateItemIcons(); // the tools, axes, clubs and vials that drew the question mark, lent a picture of their kind (ItemIcons.cs)
        Log.Info(CreatureRoles.Load(Path.Combine(AppContext.BaseDirectory, "content", "creature-roles.json")));
        ApplyRetailQuests(); // Asheron's Call 2's own quests, from the installed data (RetailQuestGameplay.cs)
        ActivateCourierQuests(); // Kingsland's authored delivery chain, after the installed NPCs and items are available.
        ApplyRestoredQuests(); // the game's quests without journal text, restored; stories, errands, culling (RestoredQuestGameplay.cs)
        ApplyRestoredQuests("wiki-quests.json", WikiQuestBase); // the old guides' quests, in Kingsland's words (content/wiki-quests.json)
        ActivateIncursions();
        NamePortals(); // every recorded portal named for where it leads (PortalNames.cs)
        // The same object placed twice on one spot (found by the world audit, WorldAudit.cs): the later copy is left out.
        if (RemoveStackedTwins() is var twins and > 0) Log.Info($"Stacked twins: {twins} object(s) placed twice on the same spot left out.");
        // Props left out of an area (content/removed-props.json): the clutter of the Cragstone ruins.
        if (world is not null) foreach (var (area, kind, count, kept) in RemovedProps.Apply(world.Population, RemovedProps.Load(Path.Combine(AppContext.BaseDirectory, "content", "removed-props.json"))))
            Log.Info($"Removed props: {count} {kind} left out of {area}" + (kept.Count == 0 ? "." :
                $"; {kept.Count} kept: " + string.Join(", ", kept.Select(a => { var (n, e) = MapCoordinates(a.At); return $"{FormatMapCoordinates(n, e)} (cell 0x{a.At.Cell:X8}, {a.At.X:0.0}, {a.At.Y:0.0}, entity 0x{a.Entity:X8})"; })) + "."));
        // Kingsland's armour rule (content/combat.json), read now so the start-up log says what is in force.
        _ = Armour;
        // Each dungeon's warden (its strongest creature, made an Elder one).
        CrownDungeonBosses();
        // MODAC2_DIAG_OMIT (a comma list of chests, caches, mines, forges, shrines): a diagnostic build of the world without a kind of
        // object, to find which kind a game crash is about (1 December 2026, the +0x3F72D crash); unset in every real world.
        if (!Omitted("chests")) PlaceTreasureChests(); // a chest beside every warden and vault shard (TreasureChestGameplay.cs)
        if (!Omitted("props")) PlaceDungeonTorches(); // two Standing Torches at each dungeon's way in and by its warden's chest (DungeonProps.cs)
        if (!Omitted("caches")) PlaceLootCaches(); // the adventurers' caches of the armoury's pieces (ArmouryGameplay.cs)
        if (!Omitted("excavation")) PlaceCragstoneExcavation(); // the Old Cragstone Excavation's Drudges, library and seal (CragstoneExcavation.cs)
        RebindMovedLifestones(); // characters bound at a lifestone that content/lifestones.json moved: bound where it stands now
        if (!Omitted("mines")) PlaceMiningStones(); // Kingsland's own mining stones beside the wilderness camps (MiningGameplay.cs)
        StartArea.Load(Path.Combine(AppContext.BaseDirectory, "content", "start-area.json")); // the Arwic start left clear of forges and springs (StartArea.cs)
        if (_world is not null) StartArea.RemovePeople(_world.Population); // and of the crowd that stood about the first spawn
        if (!Omitted("forges")) { PlaceForges(); PlaceCraftingHall(); PlaceCraftGatheringSites(); }
        if (!Omitted("shrines")) PlaceKingdomShrines(); // the configured kingdom shrines and the forts' stones (KingdomGameplay.cs)
        AuditScriptClasses(); // every kind of object placed has a class the game can run (NpcClasses.cs, ScriptClassAudit)
        DiagAreaActors(); // MODAC2_DIAG_AREA=6FA8,6FA9: what stands in those outdoor landblocks
        DiagDungeonRooms(); // MODAC2_DIAG_DUNGEON=76AE: the rooms of a landblock, which can be walked to from the arrival, and who stands in them
        AuditQuests(); // MODAC2_QUEST_AUDIT=file.tsv: every quest, where its people and creatures stand, and what is wrong (QuestAudit.cs)
        RestoreGroundItems();
        RestoreDeathCorpses();
        ActivateWorldCraft();
        Log.Info($"World clock: {WorldClock.Describe(WireTime)}. Day and night carry on across restarts (the hour follows the real clock).");
    }

    /// <summary>
    /// At start-up, after everything is placed: the kinds of object in the world whose script class the game cannot run are named in the
    /// log (a warning each), so one is found here rather than by a crash two seconds after a scene is drawn (ScriptClassAudit).
    /// </summary>
    private void AuditScriptClasses()
    {
        if (_world is null) return;
        try
        {
            using var portal = new DatReader(Path.Combine(_world.GameDirectory, "portal.dat"));
            var population = _world.Population.Actors.Values;
            var bad = ScriptClassAudit.Unrunnable(portal, population.Select(a => a.Entity));
            foreach (var (entity, why) in bad)
            {
                var some = population.Where(a => a.Entity == entity).Take(3).Select(a => a.Name).Distinct();
                Log.Warn($"Script classes: entity 0x{entity:X8} ({string.Join(", ", some)}; {population.Count(a => a.Entity == entity)} in the world): {why}. The game crashes with such an object in view.");
            }
            Log.Info($"Script classes: {population.Select(a => a.Entity).Distinct().Count()} kinds of object in the world; {bad.Count} the game's script library cannot run.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or KeyNotFoundException)
        { Log.Warn($"Script classes: the audit could not read the game's script library ({ex.Message})."); }
    }

    /// <summary>
    /// MODAC2_DIAG_DUNGEON=76AE (1 December 2026, your "the enemies are spawned above, and the player did teleport above ... all IN the hovel"):
    /// each room of that landblock with how far it is to walk from the dungeon's arrival room, whether it opens onto the outdoors, its floor,
    /// and the creatures standing in it.
    /// </summary>
    private void DiagDungeonRooms()
    {
        if (_world is null || Environment.GetEnvironmentVariable("MODAC2_DIAG_DUNGEON") is not { Length: > 0 } diag ||
            !uint.TryParse(diag, System.Globalization.NumberStyles.HexNumber, null, out var block)) return;
        var population = _world.Population;
        var dungeon = population.DungeonList.FirstOrDefault(d => d.Landblock == block);
        var from = dungeon?.Inside.Cell ?? 0;
        var far = population.Dungeons.WalkingDistances(from);
        var open = population.Dungeons.OpenToOutdoors();
        Log.Info($"Dungeon diag 0x{block:X4}: arrival 0x{from:X8} ({dungeon?.Inside.X:0.0}, {dungeon?.Inside.Y:0.0}, {dungeon?.Inside.Z:0.0}); {far.Count} room(s) can be walked to from it");
        var rooms = population.Actors.Values.Where(a => a.At.Cell >> 16 == block && OutdoorGrid.IsIndoor(a.At.Cell)).Select(a => a.At.Cell).Distinct().OrderBy(c => c).ToList();
        foreach (var cell in rooms.Concat(far.Keys.Where(c => !rooms.Contains(c))).Distinct().OrderBy(c => c))
        {
            var room = population.Dungeons[cell];
            Log.Info($"Dungeon diag 0x{block:X4}: room 0x{cell:X8} origin ({room?.X:0.0}, {room?.Y:0.0}, {room?.Z:0.0}); " +
                     $"{(far.TryGetValue(cell, out var metres) ? $"{metres:0} m from the arrival" : "NOT reachable from the arrival")}; {(open.Contains(cell) ? "OPENS ONTO THE OUTDOORS" : "sealed")}; " +
                     $"doorways to {string.Join(",", (room?.Doorways ?? new()).Select(d => (d & 0xFFFF).ToString("X")))}; " +
                     $"{population.Actors.Values.Count(a => a.At.Cell == cell && a.IsCreature)} creature(s)");
        }
    }

    /// <summary>
    /// MODAC2_DIAG_AREA=6FA8,6FA9 (1 December 2026, your "fix Cragstone: remove all unwanted props"): every kind of object standing in those
    /// outdoor landblocks, counted by name, entity and what the server takes it for.
    /// </summary>
    private void DiagAreaActors()
    {
        if (_world is null || Environment.GetEnvironmentVariable("MODAC2_DIAG_AREA") is not { Length: > 0 } diag) return;
        if (diag.StartsWith("notes:", StringComparison.Ordinal))
        {
            // MODAC2_DIAG_AREA=notes:29.9,20.2: the game's own map notes within 25 map units of that place (north, east), and what the world holds round it.
            var at = diag[6..].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            foreach (var (name, x, y) in _world.Population.MapNoteRows)
            {
                var (n, e) = NoteCoordinates(x, y);
                if (MathF.Abs(n - at[0]) <= 25 && MathF.Abs(e - at[1]) <= 25) Log.Info($"Notes diag: {n:0.0}N {e:0.0}E  {name.Replace("\n", " ")}");
            }
            var near = FromMapCoordinates(at[0], at[1]);
            Log.Info($"Notes diag: the place itself is {(near is { } p ? $"cell 0x{p.Cell:X8} ({p.X:0.0}, {p.Y:0.0}, {p.Z:0.0})" : "unknown")}");
            if (near is { } spot)
                foreach (var g in _world.Population.Actors.Values.Where(a => !OutdoorGrid.IsIndoor(a.At.Cell) && WorldPopulation.Distance(spot, a.At) is var d && float.IsFinite(d) && d <= 300)
                             .GroupBy(a => (a.Name, Kind: a.IsCreature ? "creature" : a.IsNpc ? "npc" : a.IsPortal ? "portal" : "object")).OrderBy(g => g.Key.Kind))
                    Log.Info($"Notes diag: within 300 m: {g.Count()} x {g.Key.Name} ({g.Key.Kind}) level {g.Min(a => a.Level)}-{g.Max(a => a.Level)}");
            return;
        }
        if (diag.StartsWith("npcs:", StringComparison.Ordinal))
        {
            // MODAC2_DIAG_AREA=npcs:Obelisk,Cauldron: every person or thing of the world whose name holds one of the words: its entity, who recorded it, and where it
            // stands (cell, metres in its landblock, and the map's own north and east), for placing the objects the captures never saw.
            var words = diag[5..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var a in _world.Population.Actors.Values.Where(a => a.IsNpc && (words.Length == 0 || words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))).OrderBy(a => a.Name).ThenBy(a => a.Id))
            {
                var (n, e) = MapCoordinates(a.At);
                Log.Info($"Npc diag: {a.Name} | entity 0x{a.Entity:X8} source 0x{a.NpcSourceEntity:X8} | id 0x{a.Id:X16} | cell 0x{a.At.Cell:X8} ({a.At.X:0.0}, {a.At.Y:0.0}, {a.At.Z:0.0}) | map {FormatMapCoordinates(n, e)} | {a.NpcOrigin}" +
                         $" | role {a.NpcRole} | stores {a.StoreOffers.Count} | person {(IsPerson(a) && NamedLikeAPerson(a) ? 1 : 0)} | identity 0x{WorldPopulation.NpcIdentity(a):X8} | visual 0x{a.Visual:X8} scale {a.Scale:0.##}" +
                         (a.Description.Length > 0 ? $" | says '{a.Description.Replace('\n', ' ')[..Math.Min(a.Description.Length, 600)]}'" : ""));
            }
            foreach (var (entity, name, reason) in _world.Population.NpcCoverage?.Withheld ?? [])
                if (words.Length == 0 || words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) Log.Info($"Npc diag: withheld {name} 0x{entity:X8}: {reason}");
            foreach (var (entity, name) in _world.Population.NpcCoverage?.Unplaced ?? [])
                if (words.Length == 0 || words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) Log.Info($"Npc diag: no recorded place {name} 0x{entity:X8}");
            return;
        }
        if (diag == "quests")
        {
            // MODAC2_DIAG_AREA=quests (2 December 2026, your "restore all quests of the world ... add back all NPC's and OBJECTIVE points"): each of the game's
            // own quests, whether the world offers it, who gives it and where they stand, and its journal; then the quests Kingsland wrote besides.
            var population = _world.Population;
            var offered = population.HuntQuests.GroupBy(q => q.Id).ToDictionary(g => g.Key, g => g.First());
            string Where(uint npc)
            {
                var person = population.Actors.Values.Where(a => a.IsNpc && WorldPopulation.NpcIdentity(a) == npc).MinBy(a => a.Id);
                if (person is null) return $"entity 0x{npc:X8} (not placed)";
                var (n, e) = MapCoordinates(person.At);
                return $"{person.Name} at {FormatMapCoordinates(n, e)}";
            }
            foreach (var r in population.RetailQuests.OrderBy(r => r.Class, StringComparer.Ordinal))
            {
                offered.TryGetValue(r.Id, out var h);
                Log.Info($"Quest diag: 0x{r.Id:X8} {r.Class} '{r.Name}' {r.Kind} x{r.Phases} | {(h is null ? "NOT OFFERED" : $"{h.Kind} L{h.Level} by {Where(h.Npc)}")} | {string.Join(" / ", r.Journal.Where(j => j.Length > 0).Take(2)).Replace("\n", " ")}" +
                         (h is null ? "" : $" | offered as title '{h.Title}'"));
            }
            var retail = population.RetailQuests.Select(r => r.Id).ToHashSet();
            foreach (var h in population.HuntQuests.Where(h => !retail.Contains(h.Id)).OrderBy(h => h.Title))
                Log.Info($"Quest diag: written 0x{h.Id:X8} '{h.Title}' {h.Kind} L{h.Level} by {Where(h.Npc)}");
            return;
        }
        if (diag == "arrivals")
        {
            // Each dungeon's arrival and its warden's spot, for the real-game floor check of the restored dungeons (--only hovel-floors, FLOORS_GM=1).
            foreach (var d in _world.Population.DungeonList.OrderBy(d => d.Landblock))
            {
                Log.Info($"Arrival diag: {d.Inside.Cell:X8},{d.Inside.X:0.0},{d.Inside.Y:0.0},{d.Inside.Z:0.0},{d.Name}");
                if (_wardens.TryGetValue(d.Landblock, out var w))
                    Log.Info($"Arrival diag: {w.SpawnAt.Cell:X8},{w.SpawnAt.X:0.0},{w.SpawnAt.Y:0.0},{w.SpawnAt.Z:0.0},{d.Name} (warden {w.Name})");
            }
            // The portal hall's portals (where to stand to look at them).
            var hall = _world.Population.Actors.Values.Where(a => a.IsPortal && (a.Id & 0xFFFFFF0000000000UL) == 0x8140EC0000000000UL && a.Name.StartsWith("Portal to ", StringComparison.Ordinal)).OrderBy(a => a.Id).ToList();
            if (hall.Count > 0)
                Log.Info($"Hall diag: {hall.Count} portals; first {hall[0].At.Cell:X8} ({hall[0].At.X:0.0}, {hall[0].At.Y:0.0}, {hall[0].At.Z:0.0}), middle {hall[hall.Count / 2].At.Cell:X8} ({hall[hall.Count / 2].At.X:0.0}, {hall[hall.Count / 2].At.Y:0.0}, {hall[hall.Count / 2].At.Z:0.0}), " +
                         $"last {hall[^1].At.Cell:X8} ({hall[^1].At.X:0.0}, {hall[^1].At.Y:0.0}, {hall[^1].At.Z:0.0}); spread {hall.Max(a => a.At.X) - hall.Min(a => a.At.X):0} m by {hall.Max(a => a.At.Y) - hall.Min(a => a.At.Y):0} m");
            // MODAC2_DIAG_SPOTS=01EB,01F1: every indoor creature's spawn point of those landblocks (one a room), for the real-game floor check.
            if (Environment.GetEnvironmentVariable("MODAC2_DIAG_SPOTS") is { Length: > 0 } spots)
                foreach (var block in spots.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(b => Convert.ToUInt32(b, 16)))
                    foreach (var c in _world.Population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.SpawnAt.Cell >> 16 == block && OutdoorGrid.IsIndoor(a.SpawnAt.Cell))
                                 .GroupBy(a => a.SpawnAt.Cell).Select(g => g.First()).OrderBy(a => a.SpawnAt.Cell))
                        Log.Info($"Arrival diag: {c.SpawnAt.Cell:X8},{c.SpawnAt.X:0.0},{c.SpawnAt.Y:0.0},{c.SpawnAt.Z:0.0},spot of {c.Name}");
            return;
        }
        if (diag == "props")
        {
            foreach (var a in _world.Population.Actors.Values.Where(a => _props.Contains(a.Id)).OrderBy(a => a.Id))
                Log.Info($"Prop diag: {a.Name} 0x{a.Id:X16} at 0x{a.At.Cell:X8} ({a.At.X:0.0}, {a.At.Y:0.0}, {a.At.Z:0.0}) {a.Description}");
            foreach (var d in _world.Population.DungeonList.Where(d => d.Landblock is 0x76AE or 0x7CB9))
                Log.Info($"Prop diag: dungeon {d.Name}: arrival 0x{d.Inside.Cell:X8} ({d.Inside.X:0.0}, {d.Inside.Y:0.0}, {d.Inside.Z:0.0}); exit portal 0x{d.Exit.At.Cell:X8} ({d.Exit.At.X:0.0}, {d.Exit.At.Y:0.0}, {d.Exit.At.Z:0.0})");
            return;
        }
        if (diag.StartsWith("portals:", StringComparison.Ordinal))
        {
            // MODAC2_DIAG_AREA=portals:Arwic (2 December 2026, your "the first obelisk doesnt appear in Arwic"): the world's portals whose name holds one of the words, where each stands
            // and where it puts a player (cell, metres, and the map's own north and east).
            var words = diag[8..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var a in _world.Population.Actors.Values.Where(a => a.IsPortal && (words.Length == 0 || words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))).OrderBy(a => a.Name).ThenBy(a => a.Id))
            {
                var (n, e) = MapCoordinates(a.At);
                var to = a.Destination is { } d ? $"cell 0x{d.Cell:X8} ({d.X:0.0}, {d.Y:0.0}, {d.Z:0.0}) map {FormatMapCoordinates(MapCoordinates(d).Item1, MapCoordinates(d).Item2)}" : "no destination";
                Log.Info($"Portal diag: {a.Name} | id 0x{a.Id:X16} | at cell 0x{a.At.Cell:X8} ({a.At.X:0.0}, {a.At.Y:0.0}, {a.At.Z:0.0}) map {FormatMapCoordinates(n, e)} | to {to}");
            }
            return;
        }
        if (diag.StartsWith("objects:", StringComparison.Ordinal))
        {
            // MODAC2_DIAG_AREA=objects:Tomb,Statue (2 December 2026, the wiki quests' objective points): the world's things (not creatures, people or portals) whose name holds one of
            // the words, by name and look, with how many and where one stands, to choose the model an objective point is drawn like.
            var words = diag[8..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var g in _world.Population.Actors.Values.Where(a => !a.IsCreature && !a.IsNpc && !a.IsPortal && a.Visual != 0 && (words.Length == 0 || words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase))))
                         .GroupBy(a => (a.Name, a.Visual)).OrderBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Visual))
            {
                var one = g.First(); var (n, e) = MapCoordinates(one.At);
                Log.Info($"Object diag: {g.Count()} x '{g.Key.Name}' visual 0x{g.Key.Visual:X8} entity 0x{one.Entity:X8} | e.g. {FormatMapCoordinates(n, e)} {(OutdoorGrid.IsIndoor(one.At.Cell) ? "(indoors)" : "")}");
            }
            return;
        }
        if (diag.StartsWith("recipe:", StringComparison.Ordinal))
        {
            // MODAC2_DIAG_AREA=recipe:127 (5 December 2026, a native craft refused as "invalid ingredients"): the recipe's slots as the server checks them.
            foreach (var id in diag[7..].Split(',').Select(v => uint.Parse(v.Trim())))
                if (_world.Population.Crafting.Recipes.TryGetValue(id, out var recipe))
                {
                    Log.Info($"Recipe diag: {id} '{recipe.Name}' class {recipe.Class}, ordinals {string.Join(",", recipe.SlotOrdinals)}");
                    foreach (var i in recipe.Ingredients)
                        Log.Info($"Recipe diag:   trait 0x{i.Trait:X8} amount {i.Amount} items [{string.Join(",", i.Items.Select(e => $"0x{e:X8}"))}] class 0x{i.EquipmentClass:X} ordinal {i.Ordinal} '{i.Description}'");
                }
                else Log.Info($"Recipe diag: {id} is no recipe");
            // Each material as the catalog has it and as the item templates have it (HydrateItems takes the definition from the latter).
            foreach (var m in _world.Population.Crafting.Materials.Values)
            {
                var t = _world.Population.ItemTemplates.GetValueOrDefault(m.Entity);
                Log.Info($"Recipe diag: material {m.Name} 0x{m.Entity:X8} catalog trait 0x{m.CraftTrait:X8}/{m.CraftTraitAmount}; template " +
                         (t is null ? "none" : $"trait 0x{t.CraftTrait:X8}/{t.CraftTraitAmount}{(ReferenceEquals(t, m) ? " (same object)" : "")}"));
            }
            return;
        }
        if (diag == "items")
        {
            // MODAC2_DIAG_AREA=items (2 December 2026, the wiki quests' rewards): every item template the world can give, by name, so a quest's reward is named only when the game has it.
            foreach (var t in _world.Population.ItemTemplates.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Entity))
                Log.Info($"Item diag: {t.Name} | entity 0x{t.Entity:X8} | icon 0x{(t.Icon != 0 ? t.Icon : Script2002.IconFor?.Invoke(t.Entity) ?? 0):X8}");
            return;
        }
        if (diag == "kinds")
        {
            foreach (var g in _world.Population.Actors.Values.Where(a => a.IsCreature && !a.Temporary).GroupBy(a => a.Name).OrderBy(g => g.Key))
                Log.Info($"Kind diag: {g.Key} L{g.Min(a => a.Level)}-{g.Max(a => a.Level)} x{g.Count()} (outdoors {g.Count(a => !OutdoorGrid.IsIndoor(a.At.Cell))})");
            return;
        }
        if (diag == "dungeons")
        {
            // Every landblock with rooms in the installed data: its rooms, what stands in it, and its portal name when it has one (1 December 2026, your
            // "update/restore/refresh all enemies (props/items/objects/npc's portals)" for the worlds' dungeons).
            var population = _world.Population;
            var listed = population.DungeonList.ToDictionary(d => d.Landblock);
            var indoors = population.Actors.Values.Where(a => OutdoorGrid.IsIndoor(a.At.Cell)).GroupBy(a => a.At.Cell >> 16).ToDictionary(g => g.Key, g => g.ToList());
            var landblocks = population.Surfaces.DungeonLandblocks().Concat(indoors.Keys).Distinct().OrderBy(b => b);
            foreach (var block in landblocks)
            {
                indoors.TryGetValue(block, out var inside); inside ??= [];
                // What lives on the land round it (within 3 landblocks), for naming and filling the dungeons the captures left empty.
                var around = inside.Any(a => a.IsCreature) ? "" : "; around [" + string.Join(", ", population.Actors.Values
                    .Where(a => a.IsCreature && !a.Temporary && !OutdoorGrid.IsIndoor(a.At.Cell) && Math.Abs((int)(a.At.Cell >> 24) - (int)(block >> 8)) <= 3 && Math.Abs((int)((a.At.Cell >> 16) & 255) - (int)(block & 255)) <= 3)
                    .GroupBy(a => a.Name).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key} x{g.Count()} L{g.Min(a => a.Level)}-{g.Max(a => a.Level)}")) + "]";
                var names = inside.Where(a => a.IsPortal).Select(a => a.Name).Distinct().Take(3);
                Log.Info($"Dungeon list: 0x{block:X4} rooms {population.Surfaces.RoomCount(block)}; {inside.Count(a => a.IsCreature)} creatures, {inside.Count(a => a.IsNpc)} npcs, {inside.Count(a => !a.IsCreature && !a.IsNpc && !a.IsPortal)} objects, " +
                         $"{inside.Count(a => a.IsPortal)} portals ({string.Join("; ", names)}); kinds [{string.Join(", ", inside.Where(a => a.IsCreature).GroupBy(a => a.Name).OrderByDescending(g => g.Count()).Take(6).Select(g => $"{g.Key} x{g.Count()} L{g.Min(a => a.Level)}-{g.Max(a => a.Level)}"))}]{around}; {(listed.TryGetValue(block, out var d) ? $"named '{d.Name}', levels {d.MinLevel}-{d.MaxLevel}" : "no portal into it")}");
            }
            return;
        }
        var blocks = diag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(b => uint.TryParse(b, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0).ToHashSet();
        var here = _world.Population.Actors.Values.Where(a => blocks.Contains(a.At.Cell >> 16) && !OutdoorGrid.IsIndoor(a.At.Cell)).ToList();
        foreach (var g in here.GroupBy(a => (a.Name, a.Entity, Kind: a.IsCreature ? "creature" : a.IsNpc ? "npc" : a.IsPortal ? "portal" : a.IsLifestone ? "lifestone" : "object")).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Name))
        {
            var f = g.First();
            Log.Info($"Area diag: {g.Count()} x '{g.Key.Name}' entity 0x{g.Key.Entity:X8} ({g.Key.Kind}) e.g. cell 0x{f.At.Cell:X8} ({f.At.X:0}, {f.At.Y:0}); {(f.Description.Length > 60 ? f.Description[..60] : f.Description)}");
        }
    }

    /// <summary>Whether the diagnostic variable MODAC2_DIAG_OMIT names this kind of object (see the constructor).</summary>
    private static bool Omitted(string kind) =>
        (Environment.GetEnvironmentVariable("MODAC2_DIAG_OMIT") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(kind, StringComparer.OrdinalIgnoreCase);

    private static Socket Bind(IPAddress address, int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (OperatingSystem.IsWindows())
        {
            // Stops a vanished client's ICMP "port unreachable" from breaking the next receive.
            const int sioUdpConnReset = unchecked((int)0x9800000C);
            socket.IOControl(sioUdpConnReset, new byte[4], null);
        }
        socket.Bind(new IPEndPoint(address, port));
        return socket;
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint FineTimer(uint milliseconds);

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint CoarseTimer(uint milliseconds);

    public void Run(CancellationToken cancel)
    {
        foreach (var socket in new[] { _logonSocket, _gameSocket })
            new Thread(() => Receive(socket)) { IsBackground = true }.Start();
        // Windows sleeps in steps of about 15.6 ms unless asked for finer: the 50 ms beat ran at 62.5 ms (0.4.60, your "fix
        // server load weapon speed"). A 1 ms timer while the world runs keeps the beat, every blow's timing and every reply.
        var fine = OperatingSystem.IsWindows() && TryFineTimer();
        try { RunTicks(cancel); }
        finally { if (fine) CoarseTimer(1); }
    }

    private static bool TryFineTimer()
    {
        try { return FineTimer(1) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private void RunTicks(CancellationToken cancel)
    {

        while (!cancel.IsCancellationRequested)
        {
            var started = _clock.Elapsed.TotalMilliseconds;
            lock (_gate)
            {
                try { Tick(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A temporarily locked/full save volume must not terminate every player's server thread.
                    _positionsChanged = true;
                    if (Elapsed >= _nextSaveWarning)
                    { _nextSaveWarning = Elapsed + 5; Log.Warn($"World tick could not save; retrying: {ex.Message}"); }
                }
            }
            // A steady beat (0.4.60, your "fix server load weapon speed"): the world ticks every 50 ms, the tick's own time
            // included, so a busy tick no longer pushes every blow, reply and step later still.
            var took = _clock.Elapsed.TotalMilliseconds - started;
            _ticks.Record(took, _clients.Values.Count(c => c.Playing is not null), Elapsed);
            Thread.Sleep((int)Math.Clamp(TickMilliseconds - took, 1, TickMilliseconds));
        }
    }

    /// <summary>The world's beat: a tick every this many milliseconds.</summary>
    internal const int TickMilliseconds = 50;
    private readonly TickTimes _ticks = new();

    private float Elapsed => (float)_clock.Elapsed.TotalSeconds;

    private void Receive(Socket socket)
    {
        var buffer = new byte[2048];
        while (true)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int length;
            try
            {
                length = socket.ReceiveFrom(buffer, ref from);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted) return;
                Log.Warn($"Receive failed: {ex.SocketErrorCode}");
                continue;
            }

            try
            {
                lock (_gate) Handle(buffer, length, (IPEndPoint)from, ((IPEndPoint)socket.LocalEndPoint!).Port);
            }
            catch (Exception ex)
            {
                // A malformed datagram must never stop the server.
                Log.Warn($"Dropped a {length}-byte packet from {from}: {ex.GetType().Name}: {ex.Message}");
                if (_verbose) Log.Info("  " + Convert.ToHexString(buffer, 0, length));
            }
        }
    }

    private void Handle(byte[] buffer, int length, IPEndPoint from, int localPort)
    {
        PacketFraming.Validate(buffer.AsSpan(0, length));
        using var reader = new PacketReader(new MemoryStream(buffer, 0, length));
        var packet = new NetPacket(reader);

        if (_verbose)
            Log.Info($"<- :{localPort} from {from} {packet}  {Convert.ToHexString(buffer, 0, length)}");

        if (packet.logonHeader is not null)
        {
            HandleLogon(packet, from);
            return;
        }

        if (!_clients.TryGetValue(packet.recipientId, out var client) || !client.Endpoint.Address.Equals(from.Address))
        {
            if (_verbose) Log.Info($"Packet from unknown client {from} ({packet.flags}).");
            return;
        }

        HandleData(client, packet, from);
    }

    private void HandleLogon(NetPacket packet, IPEndPoint from)
    {
        var auth = packet.logonHeader.netAuth;
        var client = _clients.Values.FirstOrDefault(c =>
            c.ConnectionSeq == auth.connectionSeq && c.Endpoint.Equals(from));

        if (client is null)
        {
            if (_clients.Count >= MaxClients)
            {
                Log.Warn($"Refused {from}: server is full.");
                return;
            }
            var account = new string(auth.accountName.Where(ch => !char.IsControl(ch)).Take(64).ToArray());
            // A banned account gets no reply: the game reports that it cannot connect.
            if (IsBanned(account, from)) return;
            client = new Connection(++_nextId, auth.connectionSeq, account, from) { LastHeard = Elapsed, ClientVersion = packet.logonHeader.clientVersion ?? "" };
            _clients[client.Id] = client;
            // The ticket (the game's --ticket option) is where a password would travel. Only its length is logged, never its contents.
            Log.Info($"Login from {from}: account '{account}', client version {packet.logonHeader.clientVersion}, " +
                     $"auth {auth.authType}, ticket {auth.cryptoData?.Length ?? 0} bytes, extra {auth.extraData?.Length ?? 0} bytes. Sending connect reply.");
        }

        if (client.Connected) return;

        client.SendPacket(_logonSocket, 0, 0, new NetPacket
        {
            connectHeader = new()
            {
                connectionAckCookie = client.Cookie,
                netId = client.Id,
                outgoingSeed = client.OutgoingSeed,
                incomingSeed = client.IncomingSeed
            }
        });
    }

    private void HandleData(Connection client, NetPacket packet, IPEndPoint from)
    {
        // A failed handshake cannot retarget an existing session. Once connected the peer keeps its UDP endpoint.
        if (client.Connected && !client.Endpoint.Equals(from)) return;
        if (!client.Connected && (!packet.flags.HasFlag(NetPacket.Flag.CONNECT_ACK) || packet.connectAckHeader != client.Cookie)) return;
        client.Endpoint = from;
        client.LastHeard = Elapsed;

        if (packet.disconnectErrorHeader is not null || packet.flags.HasFlag(NetPacket.Flag.LOGOFF))
        {
            Log.Info($"'{client.Account}' disconnected. {packet.disconnectErrorHeader}");
            Remove(client);
            return;
        }
        if (packet.connectionErrorHeader is not null)
            Log.Warn($"'{client.Account}' reported a connection error: {packet.connectionErrorHeader}");

        if (packet.flags.HasFlag(NetPacket.Flag.PAK))
            client.Acknowledge(packet.ackHeader);
        if (packet.nacksHeader is not null)
            foreach (var seq in packet.nacksHeader.Take(64))
                client.Resend(_gameSocket, seq);

        if (packet.flags.HasFlag(NetPacket.Flag.CONNECT_ACK) && !client.Connected)
        {
            if (packet.connectAckHeader != client.Cookie)
            {
                Log.Warn($"'{client.Account}' sent the wrong connect cookie.");
                return;
            }
            Log.Info($"'{client.Account}' completed the handshake.");
            client.Connect();
            client.Received.Receive(packet.seq);
            client.Send(new WorldNameMsg { worldName = new(_worldName) });
            client.Send(new CliDatInterrogationMsg
            {
                regionId = (RegionID)1,
                nameRuleLanguage = Language.English,
                supportedLanguages = [Language.English]
            });
            return;
        }

        if (packet.echoRequestHeader is not null)
        {
            client.EchoLocalTime = packet.echoRequestHeader.localTime;
            client.EchoServerTime = Elapsed;
        }

        if (!client.Connected) return;
        if (!client.Received.Receive(packet.seq)) { client.DuplicatePackets++; return; }
        foreach (var frag in packet.frags)
            client.Incoming.Add(frag);
        RelayPositionsNow(client);
    }

    /// <summary>True while <see cref="RelayPositionsNow"/> works: the viewers' queues are sent at once, not at the end of the beat.</summary>
    private bool _relayNow;

    /// <summary>
    /// Networking grade 3 (2 December 2026, your "fix networking ... see each other ... LATENCY to the next grade"): a player's position
    /// reports (the game sends them all the while it moves) go on to the players who see them as they arrive, not at the next 50 ms beat.
    /// Waiting for the beat cost up to 50 ms, and the viewer's own turn to be sent up to 50 more. Only the reports at the head of the
    /// player's line of messages go, so nothing is taken out of order; any other message waits for the beat as before.
    /// </summary>
    private void RelayPositionsNow(Connection client)
    {
        if (client.Playing is null || !client.SceneReady) return;
        _relayNow = true;
        try
        {
            client.Incoming.DequeueWhile(blob => blob.payload is { Length: >= 4 } p && BitConverter.ToUInt32(p, 0) == Op.ClientPosition,
                blob => HandleMessage(client, blob));
        }
        catch (Exception ex)
        {
            Log.Warn($"Relaying '{client.Account}' position: {ex.GetType().Name}: {ex.Message}");
        }
        finally { _relayNow = false; }
    }

    private void Tick()
    {
        var elapsed = Elapsed;
        TickProfile.Start();
        TickWorldCraft(elapsed); TickProfile.Lap("world craft");
        TickGameplay(elapsed);

        // A backup copy of the saved characters now and then, made here because this is the thread that saves them
        // (a copy made from another thread could hold the file open while a save replaces it).
        if (elapsed >= _nextBackup)
        {
            if (_nextBackup > 0)
            {
                // Critically short of space, a backup (a full copy) would take the room the saves themselves need.
                if (HostHealth.FreeSpace(_characters.FilePath) is { } free && free < HostHealth.CriticalSpaceBytes)
                    Log.Warn($"Backup skipped: only {HostHealth.Megabytes(free)} free where the saved characters are.");
                else
                {
                    var (ok, message) = CharacterBackups.Make(_characters.FilePath, DateTime.Now);
                    if (ok) Log.Info(message); else Log.Warn(message);
                }
            }
            _nextBackup = elapsed + (float)CharacterBackups.Interval.TotalSeconds;
        }

        // Room for the saves: a warning at start-up and every ten minutes while it is short (HostHealth).
        if (elapsed >= _nextSpaceCheck)
        {
            _nextSpaceCheck = elapsed + 600;
            if (HostHealth.SpaceWarning(_characters.FilePath, HostHealth.FreeSpace(_characters.FilePath)) is { } warning) Log.Warn(warning);
        }

        // Positions change many times a second, so they are written out at intervals.
        if (_positionsChanged && elapsed >= _nextPositionSave)
        {
            _nextPositionSave = elapsed + PositionSaveSeconds;
            try
            {
                _characters.Save();
                _positionsChanged = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Could not save positions: {ex.Message}");
            }
        }

        foreach (var client in _clients.Values.ToList())
        {
            if (!_clients.ContainsKey(client.Id)) continue; // replaced by its account's new login this tick (EnterWorld)
            if (elapsed - client.LastHeard > IdleTimeoutSeconds)
            {
                Log.Info($"'{client.Account}' timed out.");
                Remove(client);
                continue;
            }
            if (!client.Connected) continue;

            try
            {
                while (client.Incoming.TryDequeue(out var blob))
                {
                    var began = Stopwatch.GetTimestamp();
                    HandleMessage(client, blob);
                    NoteSlowMessage(client, blob, (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency);
                }
                TickProfile.Lap("messages");

                client.Flush(_gameSocket, WireTime, elapsed);
                TickProfile.Lap("sending");
            }
            catch (Exception ex)
            {
                // One client's bad message or a failed save must not stop the server for the others.
                Log.Warn($"Error while serving '{client.Account}': {ex.GetType().Name}: {ex.Message}");
                if (ex is InvalidDataException && ex.Message.Contains("acknowledging reliable traffic")) Remove(client);
            }
        }

        // What one player's turn queued for another earlier in the line goes out in this beat, not the next (Networking grade 3: a fellow's
        // blow, a spoken line or a step could wait a whole beat for the viewer's turn to come round).
        foreach (var client in _clients.Values.ToList())
        {
            if (!client.Connected || !_clients.ContainsKey(client.Id)) continue;
            try { client.Flush(_gameSocket, WireTime, elapsed); }
            catch (Exception ex)
            {
                Log.Warn($"Error while sending to '{client.Account}': {ex.GetType().Name}: {ex.Message}");
                if (ex is InvalidDataException && ex.Message.Contains("acknowledging reliable traffic")) Remove(client);
            }
        }
        TickProfile.Lap("sending again");
    }

    private float _nextSlowMessageNote;

    /// <summary>
    /// A message that took the beat 40 ms or more to answer, named in the log (at most one a few seconds): the 0.4 s stops of 1 December
    /// came when a player entered the world, and this says which message it was.
    /// </summary>
    private void NoteSlowMessage(Connection client, NetBlob blob, double milliseconds)
    {
        if (milliseconds < 40 || Elapsed < _nextSlowMessageNote) return;
        _nextSlowMessageNote = Elapsed + 5;
        var code = blob.payload.Length >= 4 ? BitConverter.ToUInt32(blob.payload, 0) : 0;
        var request = code == 0x00010053 && blob.payload.Length >= 8 ? $" (request 0x{BitConverter.ToUInt32(blob.payload, 4):X8})" : "";
        Log.Info($"A slow message: 0x{code:X8}{request} from '{client.Account}' took {milliseconds:0} ms, and every player waited that long.");
    }

    private void HandleMessage(Connection client, NetBlob blob)
    {
        var payload = blob.payload;
        if (payload.Length < 4) return;
        var code = BitConverter.ToUInt32(payload, 0);
        if (client.ExitAt > 0 && code is Op.ClientPosition or Op.ClientLookAt or
            (uint)MessageOpcode.Interp__InterpSEvent or (uint)MessageOpcode.CHARACTER_ENTER_GAME_EVENT) return;

        // The client sends these constantly while in the world.
        switch (code)
        {
            case Op.ClientPosition:
                if (client.Playing is { } moving && WorldData.ReadPosition(payload.AsSpan(4)) is { } position)
                {
                    if (BitConverter.ToUInt16(payload, 36) != moving.Instance ||
                        BitConverter.ToUInt16(payload, 38) != client.TeleportStamp ||
                        BitConverter.ToUInt16(payload, 40) != client.ForceStamp)
                    { client.StaleMoves++; return; } // counted for the jam investigation (logged as the player leaves)
                    if (client.ReleaseAfterMove)
                    {
                        client.ReleaseAfterMove = false;
                        if (moving.Health > 0) client.Send(Script2002.MovementFrozen(false));
                    }
                    client.ClientTime = BitConverter.ToDouble(payload, 4);
                    var beforeMove = Position(moving);
                    if (_craftRegions.Length != 0 && client.SceneReady && BlockCraftMove(client, beforeMove, position)) return;
                    if (client.Movement.Report(position.Cell, position.X, position.Y, Elapsed) is { } fast)
                    {
                        // The last position the check accepted: every accepted move was paid for out of the allowance.
                        var from = Position(moving);
                        var move = $"{fast.Distance:0} m in {fast.Seconds:0.00} s ({fast.Speed:0} m/s)";
                        if (RefuseFastMoves)
                        {
                            PutBack(client, from, position.Cell);
                            Log.Info($"Movement check: {moving.Name} moved {move} from cell 0x{from.Cell:X8} to 0x{position.Cell:X8}. " +
                                     $"Refused: put back at cell 0x{from.Cell:X8} ({from.X:F1}, {from.Y:F1}, {from.Z:F1}).");
                            client.Send(Script2002.Chat($"[movement check] {move} is faster than anyone can run, so you were put back.", 8));
                            return;
                        }
                        Log.Info($"Movement check: {moving.Name} moved {move} from cell 0x{from.Cell:X8} to 0x{position.Cell:X8}. " +
                                 "Not refused: the host chose --movecheck log.");
                        if (client.MovementReports)
                            client.Send(Script2002.Chat($"[movement check] {move}: faster than anyone can run. Not refused (the host only logs these).", 8));
                        client.Movement.Accept(position.Cell, position.X, position.Y, Elapsed);
                    }
                    if (moving.Position is not { } before || before.Cell != position.Cell ||
                        MathF.Abs(before.X - position.X) + MathF.Abs(before.Y - position.Y) > 0.2f)
                        client.LastMovedAt = Elapsed;
                    moving.Position = position;
                    if (PositionTraceLines > 0 && _positionsTraced < PositionTraceLines) // (research only: MODAC2_POSITION_TRACE=600 logs the first 600 packs a game sends, whole)
                    {
                        _positionsTraced++;
                        Log.Info($"Position trace: {moving.Name} at {Elapsed:0.000} s, game clock {client.ClientTime:0.000}, cell 0x{position.Cell:X8} ({position.X:F2}, {position.Y:F2}, {position.Z:F2}), " +
                                 $"{payload.Length} bytes from 28: {Convert.ToHexString(payload, 28, payload.Length - 28)}");
                    }
                    BroadcastPlayerPosition(client, position, BitConverter.ToUInt32(payload, 28), ReadJump(client, moving, payload));
                    _positionsChanged = true;
                    if (_craftRegions.Length != 0 && client.SceneReady && moving.Health > 0)
                        ApplyCraftMove(client, moving, beforeMove, position);
                }
                return;
            case Op.ClientForceCreate:
                // During entry the client may have the player id but not its physics object yet.
                // Resend only that object, not PlayerDesc (which completes login) or the inventory.
                if (!client.SceneReady && client.Playing is { } entering && payload.Length == 12 &&
                    BitConverter.ToUInt64(payload, 4) == entering.Id && Elapsed >= client.NextForceCreateAnswer)
                {
                    client.NextForceCreateAnswer = Elapsed + 0.25f;
                    SendEnteringAvatar(client, entering);
                }
                // In the world the game says it has no such object (a position or an effect named it before its creation came, or the game dropped it): another player's
                // body or a creature's is sent again, as it stands now (2 December 2026, the two-laptop test: the other player was never drawn).
                else if (client.SceneReady && client.Playing is not null && payload.Length == 12)
                    AnswerForceCreate(client, BitConverter.ToUInt64(payload, 4));
                return;
            case Op.ClientLookAt:
                return;
        }

        var opcode = (MessageOpcode)code;
        if (_verbose || client.Playing is null || client.ReportedMessages.Add(code))
            Log.Info($"'{client.Account}' sent {opcode} (0x{code:X8}, {payload.Length} bytes)");
        if (_verbose) Log.Info("  " + Convert.ToHexString(payload, 0, Math.Min(payload.Length, 512)));

        using var data = new AC2Reader(new MemoryStream(payload));
        data.ReadUInt32(); // opcode

        switch (opcode)
        {
            case MessageOpcode.CLIDAT_INTERROGATION_RESPONSE_EVENT:
                // No game data is patched: tell the client its files are current, then list its characters, after the title page
                // has shown a moment (TitleSeconds; TickTitlePages sends it).
                client.Send(new CliDatEndDDDMsg());
                if (TitleSeconds > 0 && _world is not null) client.CharacterListAt = Elapsed + TitleSeconds; // the world's tick sends it
                else SendCharacterList(client);
                break;

            case MessageOpcode.CLIDAT_REQUEST_DATA_EVENT:
                // The game asks for a data record its own files lack. Unanswered, it waits for it forever (a new Lugian's world
                // never finished drawing, 2026-11-27). The server reads the same installed files, so it cannot send the record
                // either; it answers "not available" as the AC2RE reference server does, and logs which record it was.
                var wanted = new CliDatRequestDataMsg(data).qdid;
                client.Send(new CliDatErrorMsg { qdid = wanted, error = 1 });
                // A game without the Hollow Crown's records (not a Remastery copy): the crown is left off all it is sent from now on,
                // and what it was just sent is sent again without it (0.4.72; the selection screen showed a square for a crown's wearer).
                if (Appearance.IsCrownRecord(wanted.did.id)) MarkCrownless(client);
                // Likewise a game without the armoury's headpieces (a Remastery copy from before 0.4.77): for this session.
                else if (MODAC2.WorldCraft.ArmouryCatalog.IsHeadgearRecord(wanted.did.id)) MarkHeadgearless(client);
                if (client.ReportedDataRequests.Add(((uint)wanted.dbType, wanted.did.id)))
                    Log.Info($"'{client.Account}'{(client.Playing is { } asking ? $" ({asking.Name})" : "")} asked for data record 0x{wanted.did.id:X8} " +
                             $"(type {wanted.dbType}, 0x{(uint)wanted.dbType:X}), which its own game files lack; answered that it is not available.");
                break;

            case MessageOpcode.CHARACTER_CREATE_EVENT:
                CreateCharacter(client, new CharacterCreateMsg(data));
                break;

            case MessageOpcode.Login__CharacterDeletion:
                var deletion = new CharacterDeletionSMsg(data);
                if (_characters.Delete(client.Account, deletion.characterId))
                {
                    RemoveGroundItems(deletion.characterId.id);
                    RemoveDeathCorpses(deletion.characterId.id);
                    Log.Info($"'{client.Account}' deleted a character.");
                    SendCharacterList(client);
                }
                break;

            case MessageOpcode.CHARACTER_ENTER_GAME_EVENT:
                EnterWorld(client, new CharacterEnterGameMsg(data).characterId);
                break;

            case MessageOpcode.Login__CharExitGame:
                if (client.Playing is { } leaving && new CharacterExitGameSMsg(data).characterId.id == leaving.Id && client.ExitAt == 0)
                {
                    // The log-off animation first, as the retail game played it (1.0.1, your "logging off, it must play the log off
                    // animation"): the 2002 Logout behaviour for the player and everyone who sees them, and the exit once it has played.
                    // A dead player, or one whose game is still arriving, leaves at once as before.
                    if (client.SceneReady && leaving.Health > 0)
                    {
                        SetCombat(client, false); ChangeTarget(client, 0);
                        StopMusic(client);
                        StopGathering(client, notify: false);
                        if (client.Trade is not null) CloseTrade(client, TradeLogout, "The trade ended: one of you left.");
                        BroadcastPlayer(client, Behavior(leaving.Id, leaving.Instance, ++client.BehaviorStamp, LogoutBehavior, locked: true));
                        client.ExitAt = Elapsed + LogoutSeconds;
                        Log.Info($"{leaving.Name} is logging off (the log-off animation, {LogoutSeconds:0.#} s).");
                    }
                    else FinishExit(client);
                }
                break;

            case MessageOpcode.Interp__InterpSEvent:
                if (client.Playing is not null) HandleScript(client, data);
                break;

            default:
                if (code == Op.SceneRenderingComplete && client.SceneCompletionPending && client.Playing is { } shown)
                {
                    client.SceneCompletionPending = false;
                    client.SceneReady = true;
                    // Movement freed again once the game has arrived (0.4.71, your "fix jammed movement after respawn / joining the
                    // game"): Resurrect frees it while the game is still on its way to the lifestone, and the game can keep the
                    // freeze it began the journey with (dead). The server never freezes movement itself, so this only undoes that.
                    if (shown.Health > 0) client.Send(Script2002.MovementFrozen(false));
                    client.ReleaseAfterMove = false;
                    client.ProtectedUntil = Elapsed + CreatureAggression.ArrivalGrace;
                    RefreshScene(client);
                    BroadcastLevel(client); // the level, once the game has the object (also after portal travel), to all who see it
                    Script2002.SendExperience(client, shown); // and the experience after it, so the bar is drawn against it
                    SendSkills(client);
                    RestoreJournal(client);
                    LendTorchInDungeon(client, shown); // a dungeon is dark: a torch in hand (TorchGameplay.cs)
                    Log.Info($"{shown.Name} is in the world: the client finished drawing the scene.");
                    // Friends hear of the first arrival only, not of each portal trip or recall.
                    if (!client.AnnouncedToFriends)
                    {
                        client.AnnouncedToFriends = true;
                        AnnounceAllegiancePresence(shown);
                        if (!Omitted("craftlist")) StartCraftKnowledge(client);
                        if (_world?.Population.Crafting is { AllRecipesKnown: true } crafting)
                            client.Send(Script2002.Chat($"Your Legions Recipe Book has {crafting.Recipes.Count} catalogued recipes. Type @recipebook to reopen it or @recipes NAME to search.", 8));
                        AnnounceToFriends(client, shown, true);
                        // The server the game is connected to, in the game itself (0.4.55), on the first arrival only.
                        if (PublicAddress is { } site)
                            client.Send(Script2002.Chat($"You are connected to {_worldName} at {site} (MOD-AC2S {VersionLine}).", 8));
                        if (string.Equals(PublicAddress, MODAC2.Online.TunnelLink.SiteHost, StringComparison.OrdinalIgnoreCase))
                            client.Send(Script2002.Chat("For questions or reports, open Messenger in the MOD-AC2S Player and message Muda (Game Master).", 8));
                        // An admin account's character hears that it plays in GM mode (GameMasterGameplay.cs).
                        if (shown.GameMaster)
                            client.Send(Script2002.Chat($"GM mode is on: {GameMasterRules.Summary}. @gm off plays this character like anyone else's.", 8));
                    }
                    // Kingsland's storyline chapter, and any raid or roaming boss under way.
                    TellStory(client);
                    TellLive(client); // the content update in force and any community event on now
                    if (client.ManualOnArrival) { client.ManualOnArrival = false; ShowManual(client, whole: false); } // the Beginner's Manual, opened
                    // A character that was left dead still needs the death notice and the interface lock, or the game
                    // offers no way back.
                    if (shown.Health == 0)
                    {
                        AnnounceDeath(client, "You are dead. Use Resurrect to return.");
                        client.Send(Script2002.Chat("You are dead. Use Resurrect (or type @resurrect) to return to your lifestone."));
                    }
                }
                break;
        }
    }

    private void EnterWorld(Connection client, InstanceId id)
    {
        var character = _characters.Find(client.Account, id);
        // The same account entering again while its earlier session still holds the character: that game is gone (it crashed
        // or was closed), so the new login takes over at once instead of being refused until the old one times out (a minute
        // of "character in world" after the crash on 30 November 01:36).
        if (character is not null && _clients.Values.FirstOrDefault(c => c != client && c.Playing == character &&
                string.Equals(c.Account, client.Account, StringComparison.OrdinalIgnoreCase)) is { } earlier)
        {
            Log.Info($"'{client.Account}' entered again: its earlier session ({earlier.Playing!.Name}, last heard {Elapsed - earlier.LastHeard:0} s ago) is replaced.");
            Remove(earlier);
        }
        var error = character is null ? CharError.ENTER_GAME_CHARACTER_NOT_OWNED
            : _world is null ? CharError.ENTER_GAME_GENERIC
            : _clients.Values.Any(c => c.Playing == character) ? CharError.ENTER_GAME_CHARACTER_IN_WORLD
            : (CharError?)null;
        if (error is not null)
        {
            Log.Warn($"'{client.Account}' could not enter the world: {error}" +
                     (_world is null ? " (the server was started without --dats)." : "."));
            client.Send(new CharacterErrorReply(error.Value));
            return;
        }

        var at = character!.Position ?? CraftStart(character);
        character.Position ??= at;
        var starters = Script2002.StarterSkills(character.Species);
        GrantLegionsStarters(character);
        GiveStarterObjective(character);
        foreach (var skill in starters) character.Skills.TryAdd(skill, 1);
        character.Skills.TryAdd(0x343, 1);
        foreach (var skill in KnownSkills(character))
            character.SkillExperience.TryAdd(skill.Id, SpentOn(character, skill));
        RefreshProfession(character);
        OfferTechniques(character); // trained attack techniques never yet on the quickslot bar (QuickslotGameplay.cs)
        RecordSeenStoryScenes(character); // the Story page's scenes of shards seen before they had scenes (VaultShardGameplay.cs)
        // A new character's kit (0.4.69, StartingKitGameplay.cs): one installed 2002 bow, sword or staff for Humans, or the
        // species' installed starter sword, held and bonded; two health and two vigor draughts, a cabbage, a bread loaf, a Death
        // Sigil, and a cloth hat, gloves, boots, tunic and pantaloons, worn. Starter weapons use native item definitions.
        if (!character.StarterGearGranted && character.StartWeapon is { } startWeapon && GiveStartingKit(character, startWeapon))
        {
            character.StarterGearGranted = true;
            character.StarterPotionGranted = true; // the kit's draughts are its potions
            character.ManualGiven = true; client.ManualOnArrival = true; // the kit's Beginner's Manual opens at the arrival (ManualGameplay.cs)
        }
        GiveManualOnce(client, character); // a character made before 0.4.75 gets its manual (ManualGameplay.cs)
        GiveSalvagingKitOnce(character); // and every character its Salvaging Kit (SalvageGameplay.cs, 1.0.4)
        if (!character.StarterGearGranted && _world!.Population.Weapons.TryGetValue(character.Species, out var weapons))
        {
            foreach (var template in weapons)
                character.Items.Add(new SavedItem { Id = 0x8180000000000000UL | ((character.Id & 0xFFFFFFFF) << 8) | (uint)(character.Items.Count + 1),
                    Entity = template.Entity, Visual = template.Visual, Implement = template.Implement, Mask = template.Mask,
                    Hand = template.Hand, Name = template.Name, CombatMode = template.CombatMode,
                    Equipped = template.Implement == character.Implement ? 0x40u : 0u, Bonded = true });
            character.StarterGearGranted = true;
        }
        AttuneStartingItems(character);
        RaiseToStartLevel(character); // the world's start level, when its rules.json sets one (ServerRulesGameplay.cs)
        // Kingsland's attributes (0.4.69): all eight at 1, and 5 points for every level already gained (a character made before).
        if (CharacterAttributes.Enabled) foreach (var name in CharacterAttributes.Names) character.Attributes.TryAdd(name, 1);
        // What was missing from the bars stays missing as Endurance and Will raise the maximums (as at a level-up).
        var missingHealth = character.HealthCap - Math.Min(character.Health, character.HealthCap);
        var missingVigor = character.VigorCap - Math.Min(character.Vigor, character.VigorCap);
        RaiseAttributes(null, character);
        if (character.Health > 0) character.Health = character.HealthCap > missingHealth ? character.HealthCap - missingHealth : 1;
        if (character.Vigor > 0) character.Vigor = character.VigorCap > missingVigor ? character.VigorCap - missingVigor : 1;
        if (!character.StarterPotionGranted && _world!.Population.HealthPotion is { } potion)
        {
            character.Items.Add(new SavedItem {
                Id = NextCharacterItemId(character), Entity = potion.Entity, Visual = potion.Visual,
                Implement = potion.Implement, Mask = potion.Mask, Hand = potion.Hand, Name = potion.Name
            });
            character.StarterPotionGranted = true;
        }
        HydrateItems(character);
        PruneJournal(character, DateTimeOffset.UtcNow); // finished quests leave the journal (QuestJournal.cs)
        // A character saved before 0.4.59 has its health and vigor in the game's own units: Kingsland's from now (KingslandScale).
        if (KingslandScale.Convert(character))
            Log.Info($"{character.Name}'s health and vigor are now in Kingsland's units: {character.Health} of {character.HealthCap}, {character.Vigor} of {character.VigorCap}.");
        // GM mode for an admin account's character (GameMasterGameplay.cs), before its health and gold go out below.
        ApplyGameMaster(client, character, entering: true);
        character.Instance++;
        if (character.Instance == 0) character.Instance = 1;
        _characters.Save();

        client.ResetOrdering();
        client.ReportedMessages.Clear();
        client.Playing = character;
        client.SkillsShown.Clear();
        client.SkillsShown.UnionWith(character.Skills.Keys);
        client.SceneReady = false;
        client.SceneCompletionPending = true;
        client.NextForceCreateAnswer = 0;
        client.CraftRecipesAt = 0;
        client.CraftRegistrySent = false;
        client.AnnouncedToFriends = false;
        client.Attacking = false;
        client.AllegianceProfileTarget = 0;
        client.Target = 0;
        client.CombatMode = PeaceMode;
        client.MusicBehavior = 0; client.MusicInstrument = 0;
        client.BehaviorStamp = 0;
        client.ExperienceAgainAt = 0;
        client.ForgetScene();
        client.SceneLifetimes.Clear();
        client.NpcTopicIndex.Clear();
        client.GreetedBy.Clear(); client.NextGreeting = 0;
        client.ShopActor = 0; client.ShopExpiresAt = 0;
        client.TeleportStamp = client.ForceStamp = client.PositionStamp = 0;
        client.Movement = new MovementTracker();
        client.Movement.Reset(at.Cell, at.X, at.Y, Elapsed);

        // The player's id and region, then the avatar object, then the character's own data.
        client.Send(new RawMessage(Op.CreatePlayer, OrderingType.UNORDERED, WorldData.CreatePlayer(character.Id)));
        client.Send(new RawMessage(Op.PlayerDescription, OrderingType.PRIVATE_ORDERED, _world!.PlayerDescription(character)));
        // The session start (the pack's list of ids, what is worn, the skills) comes before the objects it names, then the avatar itself,
        // then the chat channels: the order AC2RE's world (CharacterMessageProcessor, CHARACTER_ENTER_GAME_EVENT) sends them to the Legions
        // client. The 2002 game took the avatar and the items first, but the Legions pack, paperdoll, hotbar and chat stayed empty that way.
        if (!Experiment.Has("initlate") && !Experiment.Has("initlast")) { var init = Script2002.Initialize(character); Log.Info($"{character.Name}: session start message, {init.Body.Length} bytes (function 0x{BitConverter.ToUInt32(init.Body, 0):X8})."); client.Send(Experiment.Has("initun") ? init.WithOrdering(OrderingType.UNORDERED) : init); }
        foreach (var item in character.Items) client.Send(Script2002.Item(character, item));
        if (Experiment.Has("wm")) { client.Send(Script2002.EquipmentEvent(character)); client.Send(Script2002.ContentsEvent(character)); }
        SendEnteringAvatar(client, character);
        if (Experiment.Has("initlate")) client.Send(Script2002.Initialize(character));
        Script2002.SendVitals(client, character);
        Script2002.SendExperience(client, character);
        if (Experiment.Has("initlast")) client.Send(Script2002.Initialize(character));
        // WM_Communication function 0x1E (RefreshChannels in AC2RE's numbering) is not in the 7160 client's library (its function table maps it to
        // nothing), so sending it made the client run a function past the end of the code and crash. Only with the experiment switch.
        if (Experiment.Has("chan")) client.Send(Script2002.RefreshChannels());
        if (Experiment.Has("wmlate")) { client.Send(Script2002.EquipmentEvent(character)); client.Send(Script2002.ContentsEvent(character)); }
        // The level the target panel and experience bar show goes out once the scene is drawn (see VisualLevel): before that
        // the game may not have the object yet, and a visual update it drops would leave a gap in the object's sequence.
        Log.Info($"{character.Name} is entering the world at cell 0x{at.Cell:X8} ({at.X:F1}, {at.Y:F1}, {at.Z:F1}).");
    }

    private void SendEnteringAvatar(Connection client, SavedCharacter character) =>
        client.Send(new RawMessage(Op.CreateObject, OrderingType.UNORDERED, _world!.CreateObject(character,
            Position(character), character.Instance, client.BehaviorStamp, client.CombatMode, crown: !Crownless(client))));

    /// <summary>The 2002 Logout behaviour (AC2RE BehaviorId.Logout) and how long it plays before the player is taken out of the world.</summary>
    private const uint LogoutBehavior = 0x41000083;
    private const float LogoutSeconds = 4;

    /// <summary>The game's exit from the world answered: the exit reply, the player out of the world, the character list again.</summary>
    private void FinishExit(Connection client)
    {
        client.ExitAt = 0;
        if (client.Playing is null) return;
        client.Send(new CharacterExitGameCMsg());
        LeaveWorld(client);
        SendCharacterList(client);
    }

    private void LeaveWorld(Connection client)
    {
        if (client.Playing is not { } character) return;
        client.ExitAt = 0;
        client.ReleaseAfterMove = false;
        foreach (var observer in _clients.Values.Where(other => other != client))
        {
            foreach (var item in character.Items.Where(item => item.Equipped != 0))
                if (observer.Visible.Remove(item.Id)) observer.Send(DestroyObject(item.Id));
            if (observer.Visible.Remove(character.Id)) observer.Send(DestroyObject(character.Id));
        }
        if (client.FellowshipName is not null) LeaveFellowship(client);
        // An open trade ends at once, on the partner's screen too (build 201): the twice-a-second check finds only trades whose asker is
        // still connected, so one left by an asker who logged off stayed open on the partner's screen until the partner acted.
        if (client.Trade is not null) CloseTrade(client, TradeLogout, "The trade ended: one of you left.");
        var wasOnline = client.AnnouncedToFriends;
        if (wasOnline) AnnounceToFriends(client, character, false);
        client.AnnouncedToFriends = false;
        // A death's changes still waiting for Resurrect are in the saved state already; the next login sends it whole.
        client.PendingDeathRemovals.Clear(); client.PendingDeathWorn.Clear(); client.PendingDeathItems.Clear(); client.PendingDeathInitialize = false;
        client.Effects.Clear();
        client.EffectVelocity = client.EffectAcceleration = 1;
        client.StunnedUntil = client.StunImmuneUntil = 0;
        StopGathering(client, notify: false);
        CloseCraftBench(client, tell: false);
        client.ArmedSalvagingKit = 0;
        client.SalvagePick = 0;
        client.SalvageConfirm = 0;
        client.Playing = null;
        client.SceneReady = false;
        client.SceneCompletionPending = false;
        client.CraftRecipesAt = 0;
        client.CraftRegistrySent = false;
        if (wasOnline) AnnounceAllegiancePresence(character);
        client.ForgetScene();
        client.ShopActor = 0; client.ShopExpiresAt = 0;
        client.Attacking = false;
        _characters.Save();
        Log.Info($"{character.Name} left the world" +
                 (character.Position is { } at ? $" at cell 0x{at.Cell:X8} ({at.X:F1}, {at.Y:F1}, {at.Z:F1})." : "."));
        // Real speeds, so the movement limit can be set from real play rather than guessed.
        Log.Info($"Movement: {character.Name}'s fastest normal move this stay was {client.Movement.Fastest:0.0} m/s; " +
                 $"{client.Movement.Reported} move(s) were faster than {MovementTracker.MaxSpeed:0} m/s; " +
                 $"{client.StaleMoves} position(s) from before a server move were set aside.");
        client.StaleMoves = 0;
    }

    private void Remove(Connection client)
    {
        LeaveWorld(client);
        _clients.Remove(client.Id);
    }

    private void CreateCharacter(Connection client, CharacterCreateMsg request)
    {
        var (response, character) = _characters.Create(client.Account, request);
        if (character is null)
        {
            Log.Info($"Refused a new character for '{client.Account}': {response}.");
            client.Send(new CharacterCreatedReply(response, CharacterEntry.None));
            return;
        }

        Log.Info($"'{client.Account}' created {character.Name} ({character.Species} {character.Sex} {character.Class}).");
        client.Send(new CharacterCreatedReply(CharGenResponse.Ok, CharacterStore.Entry(character)));
    }

    /// <summary>Each login whose title page has shown long enough (<see cref="TitleSeconds"/>) is sent its character list.</summary>
    private void TickTitlePages(float elapsed)
    {
        foreach (var client in _clients.Values.Where(c => c.CharacterListAt > 0 && elapsed >= c.CharacterListAt).ToList())
        {
            client.CharacterListAt = 0;
            if (client.Playing is null) SendCharacterList(client);
        }
    }

    private void SendCharacterList(Connection client)
    {
        client.CharacterListAt = 0;
        var crown = !Crownless(client);
        var characters = _characters.For(client.Account).Select(c => CharacterStore.Entry(c, crown)).ToList();
        client.Send(new CharacterListReply(client.Account, characters));
        Log.Info($"Sent '{client.Account}' {characters.Count} character(s).");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _logonSocket.Dispose();
            _gameSocket.Dispose();
            if (_positionsChanged)
            {
                try { _characters.Save(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Could not save positions on shutdown: {ex.Message}");
                }
            }
        }
    }
}
