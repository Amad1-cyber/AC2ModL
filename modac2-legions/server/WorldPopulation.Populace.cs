// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Enemies everywhere (1.0.00 continuation, 30 November: "refresh enemies in the world surfaces all over, and in the dungeons
/// and the vaults, especially Arwic Vault"). Kingsland's own rule, as the loot by kin is: the captures and the 2002 data do
/// not say how full a dungeon or vault was.
/// <list type="number">
/// <item>Restored by name: a captured creature whose own entity the 2002 data lacks, but whose name a 2002 creature in this
/// world has (4 Drudge Outcasts and a Drudge Taskmaster in the Arwic Mines), stands where the capture saw it, as that creature.</item>
/// <item>Quiet dungeons and vaults filled: every dungeon and every interior a portal leads into (a vault's) gets about one
/// creature for every <see cref="RoomsPerCreature"/> rooms with a floor, at least <see cref="MinimumCreatures"/>: kin of those
/// already there, else the creatures that hoard its vault's glyph, else those living round the portal that leads in. The rooms
/// one arrives in stay clear. An interior that is not one of the listed dungeons (those get theirs at start-up) gets an Elder
/// warden in its furthest room. The Arwic Vault (0x00DE: 136 rooms, none inhabited) is one.</item>
/// </list>
/// </summary>
internal sealed partial class WorldPopulation
{
    internal const int RoomsPerCreature = 3, MinimumCreatures = 6, MaximumAdded = 45;
    /// <summary>How near (m) an arrival point or a portal no added creature stands.</summary>
    internal const float ArrivalClear = 20;

    /// <summary>The creatures added by <see cref="FillQuietInteriors"/>, by landblock, for checks and the log.</summary>
    internal Dictionary<uint, int> Filled { get; } = new();

    /// <summary>Captured creatures restored by name (<see cref="RestoreByName"/>).</summary>
    internal int RestoredByName { get; private set; }

    /// <summary>Captured creatures restored as their kin (<see cref="RestoreByName"/>), by captured name and the 2002 kind they took.</summary>
    internal List<(string Name, string Kin)> RestoredByKin { get; } = new();

    /// <summary>The words of a creature's name that tell its kind ("Dank Vermin Watcher": dank, vermin, watcher).</summary>
    private static string[] NameWords(string name) => name.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)
        .Where(w => w.Length >= 4 && !w.Equals("Elder", StringComparison.OrdinalIgnoreCase)).Select(w => w.ToLowerInvariant()).ToArray();

    /// <summary>How many words of its name a captured creature shares with the 2002 kind it is restored as (one word alone matched
    /// a Skeleton Captain with a Gurog Captain and an Olthoi Grub Mound with an Olthoi Soldier).</summary>
    internal const int KinSharedWords = 2;

    // The recovered Arwic Taskmaster has neither an entity nor its captured room in the installed 2002 DAT.
    private static readonly Dictionary<string, string> KnownCreatureKins = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Drudge Taskmaster"] = "Drudge Outcast"
    };

    /// <summary>
    /// Captured creatures whose own entity the 2002 data lacks. One whose name a 2002 creature in this world has stands where the
    /// capture saw it, as that creature. Since 0.4.59 (your "refresh enemies outside of the Arwic vault restore") one with no such
    /// name, but which the captures fought (its combat profile), stands there as its kin: the 2002 kind sharing at least
    /// <see cref="KinSharedWords"/> words of its name, the most and then the nearest (the Dank Vermin Watcher outside the Arwic
    /// Vault as a Dank Vermin, an Empowered Drudge Outcast as a Drudge Outcast), keeping its own name and its captured level,
    /// health and damage.
    /// </summary>
    private static int RestoreByName(WorldPopulation population, JsonElement root, DatReader portal, DatReader cells,
        Dictionary<uint, JsonElement> combat)
    {
        var creatures = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary).ToList();
        var byName = creatures.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.MinBy(a => a.Id)!, StringComparer.OrdinalIgnoreCase);
        var kinds = creatures.Where(a => !a.Name.StartsWith("Elder ", StringComparison.Ordinal) && a.WardenOf is null)
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Template: g.MinBy(a => a.Id)!, Words: NameWords(g.Key), Homes: g.Select(a => a.At).ToList())).ToList();
        var restoredByName = 0;
        foreach (var row in root.GetProperty("objects").EnumerateArray())
        {
            var name = S(row, "name");
            if (name is not { Length: > 1 } || name == "-" || name.StartsWith('%')) continue;
            uint entity, cell; ulong id;
            try { entity = Hex(S(row, "entity")); cell = Hex(S(row, "cell")); id = LongHex(S(row, "iid")); }
            catch (FormatException) { continue; }
            if (portal.contains(new DataId(entity)) || id == 0 || population.Actors.ContainsKey(id)) continue;
            var record = (cell & 0xFFFF) < 0x100 ? (cell & 0xFFFF0000) | 0xFFFF : cell;
            if (!cells.contains(new DataId(record)) && !KnownCreatureKins.ContainsKey(name)) continue;
            var at = new Placement(cell, F(row, "x"), F(row, "y"), F(row, "z"), 0);
            if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z)) continue;
            var kin = false;
            if (!byName.TryGetValue(name, out var template))
            {
                if (KnownCreatureKins.TryGetValue(name, out var knownKind))
                {
                    var knownTemplate = byName.GetValueOrDefault(knownKind) ??
                        population.Actors.Values.FirstOrDefault(a => a.IsCreature && !a.Temporary &&
                            a.Name.Equals(knownKind, StringComparison.OrdinalIgnoreCase));
                    if (knownTemplate is null) continue;
                    template = knownTemplate;
                    kin = true;
                }
                else
                {
                    if (!combat.ContainsKey(entity)) continue; // not a creature the captures saw fight: a prop, a person, a portal
                    var words = NameWords(name);
                    if (words.Length == 0) continue;
                    template = kinds.Select(k => (k.Template, Shared: k.Words.Count(words.Contains), k.Homes)).Where(k => k.Shared >= KinSharedWords)
                        .OrderByDescending(k => k.Shared).ThenBy(k => k.Homes.Min(h => FrameDistance(at, h))).ThenBy(k => k.Template.Id)
                        .Select(k => k.Template).FirstOrDefault();
                    if (template is null) continue;
                    kin = true;
                }
            }
            if (entity == template.Entity) continue;
            if (population.Surfaces.PlaceCaptured(at, out _) is not { } ground) continue;
            if (!cells.contains(new DataId(record)) &&
                (ground.Cell >> 16 != cell >> 16 || !DungeonCells.IsIndoor(ground.Cell) || !cells.contains(new DataId(ground.Cell))))
                continue;
            var copy = LiveWorld.Copy(template, id, ground);
            copy.Orientation = [F(row, "qw", 1), F(row, "qx"), F(row, "qy"), F(row, "qz")];
            // Its own captured combat profile, when the capture has one (the Arwic Mines' Drudge Outcasts: level 6, 164 health).
            if (combat.TryGetValue(entity, out var profile))
            {
                copy.Maximum = Math.Max(1, U(profile, "health", copy.Maximum)); copy.Health = copy.Maximum;
                copy.Damage = U(profile, "damage", copy.Damage); copy.Xp = U(profile, "xp", copy.Xp); copy.Level = U(profile, "level", copy.Level);
                if (F(profile, "perception") > 0) copy.Perception = F(profile, "perception");
                if (F(profile, "homesick") > 0) copy.Homesick = F(profile, "homesick");
            }
            if (kin)
            {
                // Its own name on its kin's body (the game shows the literal name); Kingsland's stand-in, so no quest is built on it.
                population.RestoredByKin.Add((name, template.Name));
                copy.Name = name; copy.NativeName = null; copy.Generated = true;
            }
            else
            {
                restoredByName++;
            }
            population.Actors[id] = copy;
        }
        return restoredByName;
    }

    /// <summary>How many creatures stand round a vault's door at least, and the ring they stand in (m from the door).</summary>
    internal const int VaultGuards = 6;
    internal const float GuardNear = 25, GuardFar = 45;
    /// <summary>How far vault guards keep from a lifestone, and from a person.</summary>
    internal const float GuardClearOfLifestone = 45, GuardClearOfPeople = 15;

    /// <summary>The creatures added round each vault's door by <see cref="GuardVaultDoors"/>, by vault.</summary>
    internal Dictionary<string, int> Guarded { get; } = new();

    /// <summary>
    /// Guards at the vaults' doors (0.4.59, your "refresh enemies outside of the Arwic vault restore"). A vault's door stands in a
    /// landblock with a portal, which <see cref="FillWilderness"/> leaves alone as a town's, so 13 of the 20 doors had nobody within
    /// 100 m (the Arwic Vault's nearest creatures were 168 m off). A door with fewer than <see cref="VaultGuards"/> creatures
    /// within <see cref="GuardFar"/> m gets the rest, <see cref="GuardNear"/> to <see cref="GuardFar"/> m round it on open land:
    /// the creatures that carry its glyph (its three commonest kinds in turn), else the kind living nearest. They keep
    /// <see cref="GuardClearOfLifestone"/> m from a lifestone and <see cref="GuardClearOfPeople"/> m from people.
    /// </summary>
    private static int GuardVaultDoors(WorldPopulation population)
    {
        var lifestones = population.Actors.Values.Where(a => a.IsLifestone).Select(a => a.At).ToList();
        var people = population.Actors.Values.Where(a => a.IsNpc).Select(a => a.At).ToList();
        var outdoors = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && OutdoorGrid.IsOutdoor(a.At.Cell)).ToList();
        var added = 0;
        foreach (var vault in population.Glyphs?.Vaults ?? [])
        {
            if (vault.Entrance is not { } gate) continue;
            var door = gate.At;
            // Measured over the ground: a vault's door room lies above or below the land round it.
            var there = outdoors.Count(a => GroundDistance(door, a.At) <= GuardFar);
            if (there >= VaultGuards) continue;
            var carriers = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.Glyph == vault.Glyph &&
                                                               !a.Name.StartsWith("Elder ", StringComparison.Ordinal) && a.WardenOf is null);
            var kinds = carriers.GroupBy(a => a.Name).OrderByDescending(g => g.Count(a => OutdoorGrid.IsOutdoor(a.At.Cell))).ThenByDescending(g => g.Count())
                .ThenBy(g => g.Key).Select(g => g.MinBy(a => a.Id)!).Take(3).ToList();
            if (kinds.Count == 0 && outdoors.Where(a => !a.Name.StartsWith("Elder ", StringComparison.Ordinal)).MinBy(a => FrameDistance(door, a.At)) is { } nearest)
                kinds.Add(nearest);
            if (kinds.Count == 0) continue;
            // The door's own landblock frame: a building's room shares it with the land outside.
            var origin = (door.Cell & 0xFFFF0000) | 1;
            var placed = 0;
            for (var n = 0; n < 24 && there + placed < VaultGuards; n++)
            {
                var angle = n * 2 * MathF.PI * 7 / 24; // round the door in steps of 105 degrees, near and far in turn
                var reach = n % 2 == 0 ? GuardNear : GuardFar - 5;
                var (cell, x, y) = OutdoorGrid.Offset(origin, door.X, door.Y, MathF.Cos(angle) * reach, MathF.Sin(angle) * reach);
                if (population.Surfaces.OpenLand(cell, x, y) is not { } at) continue;
                if (lifestones.Any(l => FrameDistance(l, at) < GuardClearOfLifestone) || people.Any(p => FrameDistance(p, at) < GuardClearOfPeople)) continue;
                var id = 0x8140F70000000000UL | ((ulong)(door.Cell >> 16) << 16) | (uint)n;
                if (population.Actors.ContainsKey(id)) continue;
                var guard = LiveWorld.Copy(kinds[placed % kinds.Count], id, at with { Heading = (byte)(n * 37) });
                guard.Generated = true;
                population.Actors[id] = guard;
                if (!population._blocks.TryGetValue(at.Cell >> 16, out var list)) population._blocks[at.Cell >> 16] = list = new();
                list.Add(guard);
                placed++;
            }
            if (placed > 0) population.Guarded[vault.PortalName] = placed;
            added += placed;
        }
        return added;
    }

    /// <summary>How far (landblocks) from existing wildlife the land counts as inhabited country, and how big a camp is.</summary>
    internal const int WildRadius = 6, CampSize = 3, MaximumWild = 4000;

    /// <summary>The creatures added in the wilderness by <see cref="FillWilderness"/>.</summary>
    internal int WildAdded { get; private set; }

    /// <summary>
    /// Enemies of the right level over all the land (30 November: "at every land places, enemies of the right level must be
    /// around"). Every landblock of open dry land within <see cref="WildRadius"/> landblocks of existing wildlife, where no
    /// creature lives in it or beside it and no town is, gets a camp of <see cref="CampSize"/>: the kind living on the nearest
    /// inhabited land, so levels rise and fall across the country as the captures have them. At most <see cref="MaximumWild"/>.
    /// </summary>
    private static int FillWilderness(WorldPopulation population)
    {
        static uint Block(Placement p) => p.Cell >> 16;
        static int Apart(uint a, uint b) { var dx = (int)(a >> 8) - (int)(b >> 8); var dy = (int)(a & 255) - (int)(b & 255); return Math.Max(Math.Abs(dx), Math.Abs(dy)); }
        var wild = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && OutdoorGrid.IsOutdoor(a.At.Cell)).ToList();
        var lived = wild.GroupBy(a => Block(a.At)).ToDictionary(g => g.Key, g => g.ToList());
        // Towns: a landblock with people, a lifestone or a portal standing in it, and the landblocks round it.
        // (Indoors too: a lifestone or a trader in a building's room still makes its landblock a town.)
        var townCentres = population.Actors.Values.Where(a => a.IsNpc || a.IsLifestone || a.IsPortal).Select(a => Block(a.At)).ToHashSet();
        IEnumerable<uint> Around(uint b)
        {
            for (var dx = -1; dx <= 1; dx++) for (var dy = -1; dy <= 1; dy++)
            {
                int x = (int)(b >> 8) + dx, y = (int)(b & 255) + dy;
                if (x is >= 0 and <= 255 && y is >= 0 and <= 255) yield return (uint)(x << 8 | y);
            }
        }
        var camped = new HashSet<uint>();
        bool NearTown(uint b) => Around(b).Any(townCentres.Contains);
        bool Lively(uint b) => Around(b).Any(n => lived.ContainsKey(n) || camped.Contains(n));
        var country = new SortedSet<uint>();
        foreach (var home in lived.Keys)
            for (var dx = -WildRadius; dx <= WildRadius; dx++)
                for (var dy = -WildRadius; dy <= WildRadius; dy++)
                {
                    int x = (int)(home >> 8) + dx, y = (int)(home & 255) + dy;
                    if (x is >= 0 and <= 255 && y is >= 0 and <= 255) country.Add((uint)(x << 8 | y));
                }
        var added = 0; var camp = 0;
        foreach (var block in country)
        {
            if (added >= MaximumWild) break;
            if (lived.ContainsKey(block) || Lively(block) || NearTown(block)) continue;
            // Open dry land near the landblock's middle.
            Placement? spot = null;
            foreach (var (x, y) in new[] { (80f, 80f), (50f, 50f), (110f, 110f), (50f, 110f), (110f, 50f), (30f, 80f), (130f, 80f), (80f, 30f), (80f, 130f) })
                if (population.Surfaces.OpenLand((block << 16) | 1, x, y) is { } open) { spot = open; break; }
            if (spot is null) continue;
            // The kind living on the nearest inhabited land (its most common one there).
            var nearest = lived.Keys.Where(l => Apart(l, block) <= WildRadius).MinBy(l => (Apart(l, block), l));
            if (!lived.TryGetValue(nearest, out var neighbours)) continue;
            var kind = neighbours.Where(a => !a.Name.StartsWith("Elder ", StringComparison.Ordinal)).GroupBy(a => a.Name)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.MinBy(a => a.Id)).FirstOrDefault();
            if (kind is null) continue;
            var placedHere = 0;
            for (var n = 0; n < CampSize; n++)
            {
                var angle = n * 2 * MathF.PI / CampSize;
                var (cell, x, y) = OutdoorGrid.Offset(spot.Cell, spot.X, spot.Y, MathF.Cos(angle) * 6, MathF.Sin(angle) * 6);
                if (population.Surfaces.OpenLand(cell, x, y) is not { } at || NearTown(cell >> 16)) continue;
                var id = 0x8140F50000000000UL | ((ulong)block << 16) | (uint)n;
                if (population.Actors.ContainsKey(id)) continue;
                var creature = LiveWorld.Copy(kind, id, at with { Heading = (byte)(n * 85) });
                creature.Generated = true;
                population.Actors[id] = creature;
                if (!population._blocks.TryGetValue(at.Cell >> 16, out var list)) population._blocks[at.Cell >> 16] = list = new();
                list.Add(creature);
                placedHere++;
            }
            if (placedHere > 0) { added += placedHere; camp++; camped.Add(block); population.CampSpots.Add(spot); } // the next landblocks see this one as lively
        }
        Log.Info($"Wilderness: {added} creatures in {camp} camps on open land within {WildRadius} landblocks of existing wildlife, each the kind " +
                 $"living nearest (the regions' own levels); towns and their neighbours left alone.");
        return added;
    }

    private static void FillQuietInteriors(WorldPopulation population)
    {
        // Every interior with rooms read: the listed dungeons, and wherever a portal (a vault's) leads indoors.
        var interiors = new Dictionary<uint, string>();
        foreach (var d in population.DungeonList) interiors[d.Landblock] = d.Name;
        foreach (var vault in population.Glyphs?.Vaults ?? [])
            if (vault.Entrance?.Destination is { } inside && OutdoorGrid.IsIndoor(inside.Cell)) interiors.TryAdd(inside.Cell >> 16, vault.PortalName);
        // A portal in a vault's entrance room leads into that vault (the Arwic one's unnamed portal to 0x00DE, its real interior).
        VaultGlyphs.Vault? VaultAt(WorldActor gate) => population.Glyphs?.Vaults.FirstOrDefault(v => v.EntranceCell == gate.At.Cell);
        foreach (var gate in population.Actors.Values.Where(a => a.IsPortal && a.Destination is { } d && OutdoorGrid.IsIndoor(d.Cell)))
            interiors.TryAdd(gate.Destination!.Cell >> 16, VaultAt(gate)?.PortalName ?? gate.Name);
        var listed = population.DungeonList.Select(d => d.Landblock).ToHashSet();
        foreach (var (block, name) in interiors.OrderBy(i => i.Key))
        {
            var rooms = population.Surfaces.RoomFloors(block).Where(r => population.Dungeons[r.Cell] is not null).ToList();
            if (rooms.Count < 4) continue;
            var inside = population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.At.Cell >> 16 == block && OutdoorGrid.IsIndoor(a.At.Cell)).ToList();
            var target = Math.Min(inside.Count + MaximumAdded, Math.Max(MinimumCreatures, rooms.Count / RoomsPerCreature));
            if (inside.Count >= target) continue;
            // Kin: those already there; else the hoarders of the vault whose portal leads here; else those round its portals.
            var gates = population.Actors.Values.Where(a => a.IsPortal && a.Destination is { } d && d.Cell >> 16 == block).ToList();
            var kin = inside.ToList();
            if (kin.Count == 0)
                foreach (var vault in (population.Glyphs?.Vaults ?? []).Where(v => v.Entrance?.Destination is { } d && d.Cell >> 16 == block ||
                             gates.Any(g => g.At.Cell == v.EntranceCell)))
                    kin.AddRange(population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && a.Glyph == vault.Glyph));
            // Else those living outdoors round the portals that lead in (one in a building's room too: measured in the frame).
            if (kin.Count == 0)
                foreach (var gate in gates)
                    kin.AddRange(population.Actors.Values.Where(a => a.IsCreature && !a.Temporary && !OutdoorGrid.IsIndoor(a.At.Cell) &&
                        FrameDistance(gate.At, a.At) <= 400));
            // The mix kept: a dungeon's own creatures in turn, so its proportions and typical level (which decides who may go in)
            // stay as they were; a vault with nobody yet takes its kin's four most common kinds. (Taking the four strongest made a
            // beginner's dungeon with one tough straggler a dungeon of stragglers, closed to newcomers.)
            var kinds = inside.Count > 0
                ? inside.Where(a => !a.Name.StartsWith("Elder ", StringComparison.Ordinal)).OrderBy(a => a.Id).ToList()
                : kin.Where(a => !a.Name.StartsWith("Elder ", StringComparison.Ordinal)).GroupBy(a => a.Name)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.MinBy(a => a.Id)!).Take(4).ToList();
            if (kinds.Count == 0) continue;
            // The rooms one arrives in (a portal's destination, a portal standing there) and rooms already inhabited stay as they are.
            var arrivals = gates.Select(g => g.Destination!).Concat(population.Actors.Values.Where(a => a.IsPortal && a.At.Cell >> 16 == block).Select(a => a.At)).ToList();
            var free = rooms.Where(r => inside.All(a => a.At.Cell != r.Cell) && arrivals.All(p => Distance(p, r) > ArrivalClear)).ToList();
            var wanted = Math.Min(target - inside.Count, free.Count);
            if (wanted <= 0) continue;
            var added = new List<WorldActor>();
            for (var n = 0; n < wanted; n++)
            {
                var room = free[(int)((long)n * free.Count / wanted)];
                var id = 0x8140F60000000000UL | ((ulong)block << 16) | (uint)n;
                if (population.Actors.ContainsKey(id)) continue;
                var copy = LiveWorld.Copy(kinds[n % kinds.Count], id, room);
                copy.Generated = true;
                population.Actors[id] = copy; added.Add(copy);
                if (!population._blocks.TryGetValue(block, out var list)) population._blocks[block] = list = new();
                list.Add(copy);
            }
            // An interior that is not a listed dungeon has no warden from start-up: its furthest creature from the way in is one.
            if (!listed.Contains(block) && added.Count > 0 && arrivals.Count > 0)
            {
                var elder = added.MaxBy(a => arrivals.Min(p => Distance(p, a.At)))!;
                elder.Name = "Elder " + elder.Name; elder.NativeName = null;
                elder.Level += 3; elder.Maximum = (uint)Math.Round(elder.Maximum * 4f); elder.Health = elder.Maximum;
                elder.Damage = (uint)Math.Max(1, Math.Round(elder.Damage * 1.5f)); elder.Xp = (uint)Math.Round(elder.Xp * 4f);
                elder.Scale *= 1.3f; elder.WardenOf = name;
            }
            population.Filled[block] = added.Count;
        }
    }
}
