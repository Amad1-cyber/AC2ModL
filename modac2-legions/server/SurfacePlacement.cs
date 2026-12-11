// SPDX-License-Identifier: AGPL-3.0-only
// Collision record order adapted from Pyrealium ac2_cell_struct.rs / ac2_physics_mesh.rs.
// Records must decode completely before their geometry can be used with the installed 6330 data.
using System.Numerics;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>Projects world placements onto actual terrain or walkable room polygons, preserving floors above terrain.</summary>
internal sealed class SurfacePlacement
{
    internal readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C)
    {
        public Vector3? Nearest(float x, float y)
        {
            var normal = Vector3.Cross(B - A, C - A);
            if (normal.Z <= 0 || normal.Z / normal.Length() < MathF.Cos(55 * MathF.PI / 180)) return null;
            if (Height(x, y) is { } z) return new(x, y, z);
            var target = new Vector2(x, y);
            var center = (A + B + C) / 3;
            Vector3 OnEdge(Vector3 a, Vector3 b)
            {
                var edge = new Vector2(b.X - a.X, b.Y - a.Y);
                var t = edge.LengthSquared() < 0.000001f ? 0 : Math.Clamp(Vector2.Dot(target - new Vector2(a.X, a.Y), edge) / edge.LengthSquared(), 0, 1);
                // Inset from the edge so the object stands inside the polygon, not in a doorway seam.
                return Vector3.Lerp(Vector3.Lerp(a, b, t), center, 0.02f);
            }
            return new[] { OnEdge(A, B), OnEdge(B, C), OnEdge(C, A) }
                .MinBy(p => Vector2.DistanceSquared(target, new(p.X, p.Y)));
        }

        /// <summary>The polygon's height over a point whichever way it faces (null when the point is not over it).</summary>
        public float? PlaneAt(float x, float y)
        {
            var determinant = (B.Y - C.Y) * (A.X - C.X) + (C.X - B.X) * (A.Y - C.Y);
            if (MathF.Abs(determinant) < 0.000001f) return null;
            var a = ((B.Y - C.Y) * (x - C.X) + (C.X - B.X) * (y - C.Y)) / determinant;
            var b = ((C.Y - A.Y) * (x - C.X) + (A.X - C.X) * (y - C.Y)) / determinant;
            return a >= -0.0001f && b >= -0.0001f && a + b <= 1.0001f ? a * A.Z + b * B.Z + (1 - a - b) * C.Z : null;
        }

        public float? Height(float x, float y)
        {
            var normal = Vector3.Cross(B - A, C - A);
            // Polygon winding distinguishes floors from ceilings. Walls and cliffs are not standing surfaces.
            if (normal.Z <= 0 || normal.Z / normal.Length() < MathF.Cos(55 * MathF.PI / 180)) return null;
            var determinant = (B.Y - C.Y) * (A.X - C.X) + (C.X - B.X) * (A.Y - C.Y);
            if (MathF.Abs(determinant) < 0.000001f) return null;
            var a = ((B.Y - C.Y) * (x - C.X) + (C.X - B.X) * (y - C.Y)) / determinant;
            var b = ((C.Y - A.Y) * (x - C.X) + (A.X - C.X) * (y - C.Y)) / determinant;
            return a >= -0.0001f && b >= -0.0001f && a + b <= 1.0001f ? a * A.Z + b * B.Z + (1 - a - b) * C.Z : null;
        }
    }

    private readonly DatReader _portal, _cells;
    private readonly TerrainGround _terrain;
    private readonly Dictionary<uint, uint[]> _roomIds;
    private readonly Dictionary<uint, Triangle[]> _rooms = new();
    /// <summary>How many of a room's polygons come from its mesh (the rest are its static objects'), for the room floors.</summary>
    private readonly Dictionary<uint, int> _meshCounts = new();
    private readonly Dictionary<uint, Triangle[]?> _meshes = new();
    private readonly Dictionary<uint, Triangle[]> _models = new();
    private readonly Dictionary<uint, Triangle[]> _land = new();
    private readonly Dictionary<uint, Vector3[][]> _meshDoorways = new();
    private readonly Dictionary<uint, Vector3[][]> _roomDoorways = new();
    private readonly Dictionary<(uint, uint), Passage?> _doorways = new();

    /// <summary>
    /// A way from one room into the next: the portal polygon both rooms have there (a wall's opening, or an opening in a floor
    /// or ceiling where stairs go through), where one stands on the first room's floor to go through it (<see cref="Approach"/>)
    /// and where one then stands on the next room's floor (<see cref="Through"/>), each the floor point nearest the portal
    /// within <see cref="SillReach"/> of its sill.
    /// </summary>
    internal readonly record struct Passage(Vector3 Middle, float Sill, Vector3 Approach, Vector3 Through);

    /// <summary>How far (m) above or below a portal's sill a floor still leads through it.</summary>
    internal const float SillReach = 1.5f;

    /// <summary>A room's portal polygons in its landblock's frame (for checks).</summary>
    internal Vector3[][] RoomDoorways(uint cell) { Room(cell); return _roomDoorways.GetValueOrDefault(cell, []); }
    private bool _frozen;
    public int DecodedMeshes => _meshes.Values.Count(m => m is not null);
    public int UnsupportedMeshes => _meshes.Values.Count(m => m is null);

    public SurfacePlacement(DatReader portal, DatReader cells)
    {
        _portal = portal; _cells = cells; _terrain = new(portal, cells);
        MasterProperty.loadMasterProperties(portal);
        _roomIds = cells.dids.Select(d => d.id).Where(DungeonCells.IsIndoor).GroupBy(id => id >> 16)
            .ToDictionary(g => g.Key, g => g.ToArray());
    }

    /// <summary>The landblocks that have rooms in the installed data (for the dungeon diagnostics).</summary>
    internal IEnumerable<uint> DungeonLandblocks() => _roomIds.Keys;

    /// <summary>How many rooms a landblock has (for the dungeon diagnostics).</summary>
    internal int RoomCount(uint landblock) => _roomIds.GetValueOrDefault(landblock)?.Length ?? 0;

    /// <summary>Whether this indoor cell is one of the world's rooms (still answered after <see cref="Freeze"/>).</summary>
    public bool IsRoom(uint cell) => _roomIds.TryGetValue(cell >> 16, out var ids) && Array.IndexOf(ids, cell) >= 0;

    /// <summary>The collision polygons of a landblock's models as read at start-up (for checks).</summary>
    internal Triangle[] LandTriangles(uint block) => _land.GetValueOrDefault(block) ?? [];

    /// <summary>The collision polygons in a room's landblock frame (for checks).</summary>
    internal Triangle[] RoomTriangles(uint cell) => Room(cell);

    /// <summary>About eye height above a placement, for <see cref="OutdoorSight"/>.</summary>
    internal const float EyeHeight = 1.4f;

    /// <summary>
    /// Whether the line between two outdoor places, <see cref="EyeHeight"/> above each, passes through none of the landscape
    /// models' collision polygons (walls, buildings, rocks, trees). Only landblocks read at start-up are consulted (every one
    /// with placements); one never read counts as open ground. Rooms are not judged here: they have their own visibility.
    /// </summary>
    internal bool OutdoorSight(Placement from, Placement to)
    {
        if (!OutdoorGrid.IsOutdoor(from.Cell) || !OutdoorGrid.IsOutdoor(to.Cell)) return true;
        int fx = (int)(from.Cell >> 24), fy = (int)((from.Cell >> 16) & 255), tx = (int)(to.Cell >> 24), ty = (int)((to.Cell >> 16) & 255);
        if (Math.Abs(tx - fx) > 1 || Math.Abs(ty - fy) > 1) return true; // further apart than anything notices or strikes
        var start = new Vector3(from.X, from.Y, from.Z + EyeHeight);
        var end = new Vector3(to.X + (tx - fx) * OutdoorGrid.Block, to.Y + (ty - fy) * OutdoorGrid.Block, to.Z + EyeHeight);
        for (var bx = Math.Min(fx, tx); bx <= Math.Max(fx, tx); bx++)
            for (var by = Math.Min(fy, ty); by <= Math.Max(fy, ty); by++)
            {
                if (!_land.TryGetValue((uint)(bx << 8 | by), out var triangles) || triangles.Length == 0) continue;
                // Into this landblock's own frame.
                var shift = new Vector3((bx - fx) * OutdoorGrid.Block, (by - fy) * OutdoorGrid.Block, 0);
                if (Obstructed(triangles, start - shift, end - shift)) return false;
            }
        return true;
    }

    /// <summary>
    /// The way between two rooms of a dungeon: each room's mesh has a portal polygon there, so the two rooms' polygons meet
    /// (their middles within a metre). Null when the rooms have no such pair (not neighbours, or a generic room shell without
    /// portal polygons), or when either room has no floor near the portal's sill (a shaft, a window onto a drop).
    /// </summary>
    internal Passage? Doorway(uint from, uint to)
    {
        if (from == to || !OutdoorGrid.SameDungeon(from, to)) return null;
        lock (_doorways)
        {
            if (_doorways.TryGetValue((from, to), out var known)) return known;
            Room(from); Room(to);
            static Vector3 Middle(Vector3[] polygon) => polygon.Aggregate(Vector3.Zero, (sum, v) => sum + v) / polygon.Length;
            Vector3[]? best = null; var bestDistance = 1.0f;
            foreach (var a in _roomDoorways.GetValueOrDefault(from, []))
                foreach (var b in _roomDoorways.GetValueOrDefault(to, []))
                    if (Vector3.Distance(Middle(a), Middle(b)) is var d && d < bestDistance) { bestDistance = d; best = a; }
            Passage? passage = null;
            if (best is not null)
            {
                var middle = Middle(best);
                var sill = best.Min(v => v.Z);
                if (FloorNear(from, middle, sill) is { } approach && FloorNear(to, middle, sill) is { } through)
                    passage = new Passage(middle, sill, approach, through);
            }
            return _doorways[(from, to)] = passage;
        }
    }

    /// <summary>The point of a room's floor nearest (over the ground) to a portal's middle, within <see cref="SillReach"/> of its sill.</summary>
    private Vector3? FloorNear(uint room, Vector3 middle, float sill)
    {
        Vector3? best = null; var bestDistance = float.PositiveInfinity;
        foreach (var triangle in Room(room))
            if (triangle.Nearest(middle.X, middle.Y) is { } p && MathF.Abs(p.Z - sill) <= SillReach &&
                Vector2.DistanceSquared(new(p.X, p.Y), new(middle.X, middle.Y)) is var d && d < bestDistance)
            { bestDistance = d; best = p; }
        return best;
    }

    /// <summary>Creature sight checks landscape models outdoors and cached room collision polygons indoors.</summary>
    internal bool CreatureSight(Placement from, Placement to)
    {
        if (OutdoorGrid.IsOutdoor(from.Cell) && OutdoorGrid.IsOutdoor(to.Cell)) return OutdoorSight(from, to);
        if (!OutdoorGrid.SameDungeon(from.Cell, to.Cell)) return false;
        var start = new Vector3(from.X, from.Y, from.Z + EyeHeight);
        var end = new Vector3(to.X, to.Y, to.Z + EyeHeight);
        return !Obstructed(Room(from.Cell), start, end) &&
            (from.Cell == to.Cell || !Obstructed(Room(to.Cell), start, end));
    }

    private static bool Obstructed(Triangle[] triangles, Vector3 start, Vector3 end)
    {
        var low = Vector3.Min(start, end);
        var high = Vector3.Max(start, end);
        foreach (var triangle in triangles)
        {
            var min = Vector3.Min(triangle.A, Vector3.Min(triangle.B, triangle.C));
            var max = Vector3.Max(triangle.A, Vector3.Max(triangle.B, triangle.C));
            if (max.X < low.X || min.X > high.X || max.Y < low.Y || min.Y > high.Y || max.Z < low.Z || min.Z > high.Z) continue;
            if (Crosses(triangle, start, end)) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the segment from <paramref name="p"/> to <paramref name="q"/> passes through the triangle (Möller–Trumbore),
    /// leaving out its first and last 5 cm so what a body stands on or against does not count.
    /// </summary>
    internal static bool Crosses(Triangle t, Vector3 p, Vector3 q)
    {
        var direction = q - p;
        var length = direction.Length();
        if (length < 0.1f) return false;
        Vector3 e1 = t.B - t.A, e2 = t.C - t.A;
        var h = Vector3.Cross(direction, e2);
        var a = Vector3.Dot(e1, h);
        if (MathF.Abs(a) < 1e-7f) return false; // parallel to the triangle
        var f = 1 / a;
        var s = p - t.A;
        var u = f * Vector3.Dot(s, h);
        if (u is < 0 or > 1) return false;
        var k = Vector3.Cross(s, e1);
        var v = f * Vector3.Dot(direction, k);
        if (v < 0 || u + v > 1) return false;
        var along = f * Vector3.Dot(e2, k) * length; // metres from p
        return along > 0.05f && along < length - 0.05f;
    }

    /// <summary>What a standing surface is: the landscape, the top of one of the landblock's models (a deck, a bridge, a rock, a
    /// roof, a tree), or a building's or dungeon's room floor.</summary>
    internal enum SurfaceKind { Terrain, Model, Room }

    /// <summary>Every standing surface at the placement's x and y, with the cell it belongs to.</summary>
    internal List<(uint Cell, float Z, SurfaceKind Kind)> Surfaces(Placement at)
    {
        var candidates = new List<(uint Cell, float Z, SurfaceKind Kind)>();
        if (OutdoorGrid.IsOutdoor(at.Cell) && _terrain.At(at.Cell, at.X, at.Y) is { } terrain)
            candidates.Add((OutdoorGrid.CellAt(at.Cell >> 16, at.X, at.Y), terrain, SurfaceKind.Terrain));
        if (OutdoorGrid.IsOutdoor(at.Cell))
            foreach (var t in Land(at.Cell >> 16))
                if (t.Height(at.X, at.Y) is { } z) candidates.Add((at.Cell, z, SurfaceKind.Model));
        // Building floors may be above the landscape, even for placements recorded in an outdoor cell.
        var ids = DungeonCells.IsIndoor(at.Cell) ? new[] { at.Cell } : _roomIds.GetValueOrDefault(at.Cell >> 16, []);
        foreach (var id in ids)
            foreach (var triangle in Room(id))
                if (triangle.Height(at.X, at.Y) is { } z && float.IsFinite(z)) candidates.Add((id, z, SurfaceKind.Room));
        if (candidates.Count == 0 && DungeonCells.IsIndoor(at.Cell))
            foreach (var id in _roomIds.GetValueOrDefault(at.Cell >> 16, []).Where(id => id != at.Cell))
                foreach (var triangle in Room(id))
                    if (triangle.Height(at.X, at.Y) is { } z && float.IsFinite(z)) candidates.Add((id, z, SurfaceKind.Room));
        return candidates;
    }

    /// <summary>
    /// Open dry land at a point outdoors: the landscape there, above the water, not a cave mouth or a cliff, with nothing standing
    /// on it (no roof, rock, deck or building's floor over it); null otherwise. For camps of creatures in the wilderness.
    /// </summary>
    internal Placement? OpenLand(uint cell, float x, float y)
    {
        if (!OutdoorGrid.IsOutdoor(cell) || _terrain.At(cell, x, y) is not { } height || height <= _terrain.SeaLevel + 0.5f) return null;
        var at = new Placement(OutdoorGrid.CellAt(cell >> 16, x, y), x, y, height + 0.05f, 0);
        return Surfaces(at).All(s => s.Kind == SurfaceKind.Terrain) ? at : null;
    }

    /// <summary>The landscape's height (m) at a point of a landblock (the diagnostics: whether a room lies under the hill or above it).</summary>
    internal float? TerrainHeight(uint landblock, float x, float y) => _terrain.At(OutdoorGrid.CellAt(landblock, x, y), x, y);

    public Placement? Ground(Placement at)
    {
        var candidates = Surfaces(at);
        if (candidates.Count == 0) return null;
        var chosen = candidates.MinBy(c => MathF.Abs(c.Z + 0.05f - at.Z));
        return at with { Cell = chosen.Cell, Z = chosen.Z + 0.05f };
    }

    /// <summary>
    /// One standing point in each room of a landblock: the middle of its largest floor polygon, checked to stand on that room's
    /// floor. Used to place the creatures of a new dungeon (LiveWorld) in rooms the 2002 data has.
    /// </summary>
    public List<Placement> RoomFloors(uint landblock, bool roofedOnly = false)
    {
        var points = new List<Placement>();
        foreach (var id in _roomIds.GetValueOrDefault(landblock, []).OrderBy(id => id))
            if (RoomFloor(id, roofedOnly) is { } point) points.Add(point);
        return points;
    }

    private static bool Walkable(Triangle t) { var n = Vector3.Cross(t.B - t.A, t.C - t.A); return n.Z > 0 && n.Z / n.Length() >= MathF.Cos(55 * MathF.PI / 180); }
    private static float Area(Triangle t) => Vector3.Cross(t.B - t.A, t.C - t.A).Length() / 2;

    /// <summary>A room's own polygons: its mesh when that has a floor of its own, else everything in it (the static objects standing in it as well).</summary>
    private Triangle[] OwnPolygons(uint id)
    {
        // A room's own mesh gives its floor; the static objects standing in it (stairs, rafts, rubble) are used only when the mesh has no floor of its own.
        var all = Room(id);
        return _meshCounts.GetValueOrDefault(id) is > 0 and var meshCount && all.Take(meshCount).Any(Walkable) ? all.Take(meshCount).ToArray() : all;
    }

    private static Triangle[] RoofsOf(Triangle[] room) =>
        room.Where(t => Vector3.Cross(t.B - t.A, t.C - t.A) is { Z: < 0 } n && -n.Z / n.Length() >= 0.2f).ToArray();

    /// <summary>One room's standing point: the middle of the lowest large floor polygon that has the room's own roof over it (see <see cref="RoomFloors"/>).</summary>
    private Placement? RoomFloor(uint id, bool roofedOnly)
    {
        var room = OwnPolygons(id);
        // A room's polygons include the outside of its block of rock (outward-facing, so its top face is "up"): the largest
        // upward polygon of the Hovel's rooms was that rock's top, 20 m over the cave, and creatures and the arrival stood on
        // it (1 December 2026, "the enemies are spawned above, and the player did teleport above"). The floor to stand on has
        // the room's own roof over it: a polygon facing down above it. Rooms with no such roof keep the largest upward polygon.
        var roofs = RoofsOf(room);
        var floors = room.Where(Walkable).OrderByDescending(Area).ToList();
        Triangle? floor = null;
        if (roofs.Length > 0)
            foreach (var candidate in floors.Take(400))
            {
                if (Area(candidate) < 0.25f) break;
                var middle = (candidate.A + candidate.B + candidate.C) / 3;
                if (!Roofed(roofs, middle.X, middle.Y, middle.Z)) continue;
                // The first roofed polygon is the largest; of the roofed polygons at least a quarter its size the lowest is the cave's own ground
                // (a dungeon's halls have upper levels and ledges the game's own physics lets a body fall through: 1 December 2026, checked in
                // the real game in the restored dungeons).
                if (floor is null) { floor = candidate; continue; }
                if (Area(candidate) < Area(floor.Value) * 0.25f) break;
                if (middle.Z < (floor.Value.A.Z + floor.Value.B.Z + floor.Value.C.Z) / 3 - 0.5f) floor = candidate;
            }
        var roofedFloor = floor is not null;
        floor ??= floors.Cast<Triangle?>().FirstOrDefault();
        if (floor is not { } chosen || Area(chosen) < (roofedFloor ? 0.25f : 1) || roofedOnly && !roofedFloor) return null;
        var centre = (chosen.A + chosen.B + chosen.C) / 3;
        return Ground(new Placement(id, centre.X, centre.Y, centre.Z + 0.3f, 0)) is { } at && at.Cell == id && MathF.Abs(at.Z - centre.Z) < 0.5f ? at : null;
    }

    /// <summary>Whether one of a room's downward-facing polygons (its roof) lies over a floor point, between 2 and 40 m above it.</summary>
    private static bool Roofed(Triangle[] roofs, float x, float y, float z)
    {
        foreach (var roof in roofs)
            if (roof.PlaneAt(x, y) is { } above && above > z + 2 && above < z + 40) return true;
        return false;
    }

    /// <summary>How close (m) a captured height must come to a 2002 surface for the capture to be trusted about which one.</summary>
    public const float CaptureTrust = 1.0f;

    /// <summary>
    /// Where a captured placement stands (the captures come from later clients, whose ground can lie elsewhere: one creature
    /// stood at Z 89.75 where this game's terrain is at 0). When the captured height comes within <see cref="CaptureTrust"/> of a
    /// 2002 surface, that surface (a deck, a bridge, an upper floor). Otherwise the capture cannot say which surface was meant,
    /// and the nearest one to a wrong height can be a roof, a rock or a treetop: it stands on the ground instead, the lowest
    /// building floor when inside one, else the landscape. <paramref name="lowered"/> is how far that brought it down.
    /// </summary>
    public Placement? PlaceCaptured(Placement at, out float lowered)
    {
        lowered = 0;
        var grounded = NearestGround(at);
        // Outdoors only: a dungeon stacks its rooms, so its lowest floor can be another level (a capture's height there still
        // picks the nearest floor).
        if (grounded is null || !OutdoorGrid.IsOutdoor(at.Cell) || MathF.Abs(grounded.Z - at.Z) <= CaptureTrust) return grounded;
        var surfaces = Surfaces(grounded);
        var floor = surfaces.Where(s => s.Kind == SurfaceKind.Room).OrderBy(s => s.Z).Cast<(uint Cell, float Z, SurfaceKind Kind)?>().FirstOrDefault()
                    ?? surfaces.Where(s => s.Kind == SurfaceKind.Terrain).Cast<(uint Cell, float Z, SurfaceKind Kind)?>().FirstOrDefault();
        if (floor is not { } ground || grounded.Z - (ground.Z + 0.05f) <= 0.5f) return grounded;
        lowered = grounded.Z - (ground.Z + 0.05f);
        return grounded with { Cell = ground.Cell, Z = ground.Z + 0.05f };
    }

    /// <summary>A capture can name a doorway/hole instead of the floor. Search at most four metres for a verified surface.</summary>
    public Placement? NearestGround(Placement at)
    {
        if (Ground(at) is { } exact) return exact;
        if (DungeonCells.IsIndoor(at.Cell))
        {
            var target = new Vector3(at.X, at.Y, at.Z);
            var closest = Room(at.Cell).Select(t => t.Nearest(at.X, at.Y)).Where(p => p.HasValue)
                .Select(p => at with { X = p!.Value.X, Y = p.Value.Y, Z = p.Value.Z + 0.05f })
                .OrderBy(p => Vector3.DistanceSquared(new(p.X, p.Y, p.Z), target))
                // Tiny decoration triangles can be numerically unstable at their edge. Require the normal sampler
                // to reproduce the standing point before using it as a fallback spawn.
                .FirstOrDefault(p => Ground(p) is { } checkedPoint && checkedPoint.Cell == p.Cell && MathF.Abs(checkedPoint.Z - p.Z) < 0.01f);
            if (closest is not null) return closest;
        }
        for (var ring = 1; ring <= 40; ring++)
        {
            var radius = ring * 0.5f;
            var found = new List<Placement>();
            for (var step = 0; step < 16; step++)
            {
                var angle = step * MathF.PI / 8;
                var dx = MathF.Cos(angle) * radius; var dy = MathF.Sin(angle) * radius;
                var sample = at with { X = at.X + dx, Y = at.Y + dy };
                if (OutdoorGrid.IsOutdoor(at.Cell))
                {
                    var offset = OutdoorGrid.Offset(at.Cell, at.X, at.Y, dx, dy);
                    sample = sample with { Cell = offset.Cell, X = offset.X, Y = offset.Y };
                }
                if (Ground(sample) is { } placed) found.Add(placed);
            }
            if (found.Count > 0) return found.MinBy(p => MathF.Abs(p.Z - at.Z));
        }
        return null;
    }

    /// <summary>
    /// Where a teleport to a map position lands (0.4.55): the landscape at that point, or the nearest standing landscape within
    /// 20 m when the point itself is water, a cave mouth or a cliff; null when there is none. Landblocks nothing stands in are
    /// not kept after start-up: their landscape (and their neighbours', for the search) is read from the game's cell_1.dat
    /// then, once. <paramref name="read"/> is how many landblocks that took.
    /// </summary>
    /// <summary>Whether a landblock's landscape is in memory (for checks).</summary>
    internal bool KnowsLandscape(uint landblock) => _terrain.Has(landblock);

    /// <summary>Checks a custom portal's authored height and exact cell against installed standing surfaces.</summary>
    internal bool CanLandPortal(Placement at, string gameDirectory)
    {
        if (OutdoorGrid.IsOutdoor(at.Cell))
        {
            if (OutdoorGrid.CellAt(at.Cell >> 16, at.X, at.Y) != at.Cell) return false;
        }
        else if (!IsRoom(at.Cell)) return false;

        bool OnSurface(SurfacePlacement surfaces) =>
            surfaces.Surfaces(at).Any(s => s.Cell == at.Cell && MathF.Abs(s.Z - at.Z) <= 3);
        if (OnSurface(this)) return true;
        if (OutdoorGrid.IsOutdoor(at.Cell) && _terrain.Has(at.Cell >> 16) && _land.ContainsKey(at.Cell >> 16) ||
            OutdoorGrid.IsIndoor(at.Cell) && _rooms.ContainsKey(at.Cell)) return false;

        // Rooms and landblocks without placements may not have been loaded at startup.
        using var portal = new DatReader(Path.Combine(gameDirectory, "portal.dat"));
        using var cells = new DatReader(Path.Combine(gameDirectory, "cell_1.dat"));
        return OnSurface(new SurfacePlacement(portal, cells));
    }

    internal Placement? LandscapeNear(Placement at, string gameDirectory, out int read)
    {
        read = 0;
        if (!OutdoorGrid.IsOutdoor(at.Cell)) return null;
        int bx = (int)(at.Cell >> 24), by = (int)((at.Cell >> 16) & 255);
        var missing = new List<uint>();
        for (var dx = -1; dx <= 1; dx++)
            for (var dy = -1; dy <= 1; dy++)
                if (bx + dx is >= 0 and <= 255 && by + dy is >= 0 and <= 255 && !_terrain.Has((uint)((bx + dx) << 8 | (by + dy))))
                    missing.Add((uint)((bx + dx) << 8 | (by + dy)));
        var path = Path.Combine(gameDirectory, "cell_1.dat");
        if (missing.Count > 0 && _frozen && File.Exists(path))
            try
            {
                using var cells = new DatReader(path);
                foreach (var block in missing)
                {
                    var id = new DataId((block << 16) | 0xFFFF);
                    if (cells.contains(id)) { _terrain.Add(block, cells.readFileBytes(id)); read++; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or KeyNotFoundException) { }
        for (var ring = 0; ring <= 40; ring++)
        {
            var radius = ring * 0.5f;
            for (var step = 0; step < (ring == 0 ? 1 : 16); step++)
            {
                var angle = step * MathF.PI / 8;
                var (cell, x, y) = OutdoorGrid.Offset(at.Cell, at.X, at.Y, MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
                if (_terrain.At(cell, x, y) is { } z) return new Placement(cell, x, y, z + 0.05f, at.Heading);
            }
        }
        return null;
    }

    // Detach the runtime sampler from the DAT readers that WorldPopulation.Load disposes.
    public void Freeze(IEnumerable<Placement> placements)
    {
        foreach (var block in placements.Select(p => p.Cell >> 16).Distinct())
        {
            foreach (var id in _roomIds.GetValueOrDefault(block, [])) Room(id);
            for (var dx = -1; dx <= 1; dx++) for (var dy = -1; dy <= 1; dy++)
            {
                var x = (int)(block >> 8) + dx; var y = (int)(block & 255) + dy;
                if (x is >= 0 and <= 255 && y is >= 0 and <= 255)
                    _terrain.At((uint)((x << 24) | (y << 16) | 1), 5, 5);
            }
        }
        _terrain.Freeze(); _frozen = true;
    }

    private Triangle[] Room(uint id)
    {
        if (_rooms.TryGetValue(id, out var known)) return known;
        if (_frozen) return [];
        var result = new List<Triangle>();
        if (_cells.contains(new DataId(id)))
        {
            var bytes = _cells.readFileBytes(new DataId(id));
            if (bytes.Length >= 40 && BitConverter.ToUInt32(bytes) == id)
            {
                float F(int offset) => BitConverter.ToSingle(bytes, offset);
                var origin = new Vector3(F(4), F(8), F(12));
                var rotation = new Quaternion(F(20), F(24), F(28), F(16));
                var mesh = BitConverter.ToUInt32(bytes, 36);
                if (float.IsFinite(origin.LengthSquared()) && MathF.Abs(rotation.LengthSquared() - 1) < 0.01f && mesh >> 24 == 1)
                {
                    if (!_meshes.TryGetValue(mesh, out var local))
                    {
                        var doorways = Array.Empty<Vector3[]>();
                        local = _portal.contains(new DataId(mesh)) ? ReadMesh(_portal.readFileBytes(new DataId(mesh)), mesh, out doorways) : null;
                        _meshes[mesh] = local;
                        _meshDoorways[mesh] = doorways;
                    }
                    if (local is not null)
                        foreach (var t in local)
                            result.Add(new(Vector3.Transform(t.A, rotation) + origin, Vector3.Transform(t.B, rotation) + origin,
                                Vector3.Transform(t.C, rotation) + origin));
                    _meshCounts[id] = result.Count;
                    _roomDoorways[id] = _meshDoorways.GetValueOrDefault(mesh, [])
                        .Select(d => d.Select(v => Vector3.Transform(v, rotation) + origin).ToArray()).ToArray();
                    // The generic C3..CA room shells have no collision polygons. Their floors are static entities.
                    try
                    {
                        using var r = new AC2Reader(new MemoryStream(bytes));
                        r.ReadBytes(32); var flags = r.ReadUInt32(); r.ReadUInt32();
                        r.ReadList(() => new CCellPortal(r));
                        r.ReadList(r.ReadLocalCellId); r.Align(4); r.ReadList(r.ReadLocalCellId); r.Align(4);
                        if ((flags & 2) != 0)
                        {
                            var entities = new EntityGroupDesc(r);
                            result.AddRange(Entities(entities, Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(origin)));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or ArgumentException or KeyNotFoundException or NullReferenceException) { }
                }
            }
        }
        return _rooms[id] = result.ToArray();
    }

    private Triangle[] Land(uint block)
    {
        if (_land.TryGetValue(block, out var known)) return known;
        if (_frozen) return [];
        var did = new DataId((block << 16) | 0xFFFE);
        var result = new List<Triangle>();
        if (_cells.contains(did))
            try
            {
                using var r = _cells.getFileReader(did);
                var info = new CLandBlockInfo(r);
                if (info.did == did && r.BaseStream.Position == r.BaseStream.Length)
                    result.AddRange(Entities(info.entities, Matrix4x4.Identity));
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or KeyNotFoundException or NullReferenceException) { }
        return _land[block] = result.ToArray();
    }

    private IEnumerable<Triangle> Entities(EntityGroupDesc group, Matrix4x4 frame)
    {
        foreach (var entity in group.entities.Where(e => e.type == EntityType.Physics))
        {
            var transform = entity.packFlags.HasFlag(EntityDesc.PackFlag.OFFSET) ? Frame(entity.offset) : Matrix4x4.Identity;
            if (entity.packFlags.HasFlag(EntityDesc.PackFlag.SCALE)) transform = Matrix4x4.CreateScale(entity.scale) * transform;
            transform *= frame;
            foreach (var t in Model(entity.dataId.id)) yield return Transform(t, transform);
        }
    }

    /// <summary>
    /// An entity's placement in its landblock. AC2RE reads the 2002 frame's sixteen floats into a Matrix4x4 in order, but they
    /// are not a matrix: the origin (x, y, z), the rotation as a quaternion (w, x, y, z), then the same rotation as a 3x3
    /// matrix. (Used as a matrix it put every outdoor model's polygons hundreds of metres off, found by the 0.4.44 wall checks.)
    /// </summary>
    internal static Matrix4x4 Frame(Matrix4x4 packed)
    {
        var rotation = new Quaternion(packed.M21, packed.M22, packed.M23, packed.M14);
        rotation = rotation.LengthSquared() > 0.0001f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
        return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(packed.M11, packed.M12, packed.M13);
    }

    private static Triangle Transform(Triangle t, Matrix4x4 frame) =>
        new(Vector3.Transform(t.A, frame), Vector3.Transform(t.B, frame), Vector3.Transform(t.C, frame));

    private readonly Dictionary<uint, float> _bodyRadii = new();

    /// <summary>
    /// The radius of a creature's body on the ground, in metres (its model's physics radius, the setup's own <c>radius</c>, or its
    /// widest collision cylinder, times the visual's scale), or 0 when the data does not say. Build 236: a creature fighting a
    /// player stands at a distance that suits its size (<see cref="CreatureAggression.StandOff"/>).
    /// </summary>
    public float BodyRadius(uint visual)
    {
        if (_bodyRadii.TryGetValue(visual, out var known)) return known;
        var radius = 0f;
        try { radius = RadiusOf(visual, 0); }
        // (After loading the data file is closed: a kind first seen then keeps the default size, see CreatureAggression.StandOff.)
        catch (Exception ex) when (ex is IOException or ArgumentException or KeyNotFoundException or NullReferenceException or InvalidDataException or EndOfStreamException or ObjectDisposedException) { }
        return _bodyRadii[visual] = float.IsFinite(radius) && radius > 0 ? radius : 0;
    }

    private float RadiusOf(uint id, int depth)
    {
        if (depth > 16 || id == 0 || !_portal.contains(new DataId(id))) return 0;
        using var r = _portal.getFileReader(new DataId(id));
        switch (id >> 24)
        {
            case 0x47:
                var entity = new EntityDesc(r);
                return entity.dataId.id != id ? RadiusOf(entity.dataId.id, depth + 1) : 0;
            case 0x1F:
                var visual = new VisualDesc(r);
                var roots = visual.pgdDescTable?.Values.Where(p => p.setupDid.id != 0 && (uint)p.parentKey == 0).ToArray() ?? [];
                var found = roots.Length > 0 ? roots.Max(p => RadiusOf(p.setupDid.id, depth + 1))
                    : visual.parentDid.id != 0 ? RadiusOf(visual.parentDid.id, depth + 1) : 0;
                return visual.packFlags.HasFlag(VisualDesc.PackFlag.SCALE) ? found * visual.scale.X : found;
            case 4:
                var setup = new CSetup(r);
                var cylinder = setup.cylspheres.Count > 0 ? setup.cylspheres.Max(c => c.radius) : 0;
                return setup.radius > 0 ? setup.radius : cylinder;
            default:
                return 0;
        }
    }

    private Triangle[] Model(uint id, int depth = 0)
    {
        if (_models.TryGetValue(id, out var known)) return known;
        if (depth > 16 || !_portal.contains(new DataId(id))) return [];
        var result = new List<Triangle>();
        try
        {
            using var r = _portal.getFileReader(new DataId(id));
            switch (id >> 24)
            {
                case 0x47:
                    var entity = new EntityDesc(r);
                    if (entity.type == EntityType.Physics && entity.dataId.id != id) result.AddRange(Model(entity.dataId.id, depth + 1));
                    break;
                case 0x1F:
                    var visual = new VisualDesc(r);
                    var roots = visual.pgdDescTable?.Values.Where(p => p.setupDid.id != 0 && (uint)p.parentKey == 0).ToArray() ?? [];
                    if (roots.Length > 0)
                        foreach (var part in roots) result.AddRange(Model(part.setupDid.id, depth + 1));
                    else if (visual.parentDid.id != 0) result.AddRange(Model(visual.parentDid.id, depth + 1));
                    if (visual.packFlags.HasFlag(VisualDesc.PackFlag.SCALE))
                        result = result.Select(t => Transform(t, Matrix4x4.CreateScale(visual.scale))).ToList();
                    break;
                case 4:
                    var setup = new CSetup(r);
                    if (r.BaseStream.Position != r.BaseStream.Length) break;
                    var pose = setup.placementFrames.GetValueOrDefault(0u) ?? setup.placementFrames.Values.FirstOrDefault();
                    var frames = new List<Matrix4x4>();
                    for (var i = 0; i < setup.meshes.Count; i++)
                    {
                        var frame = Matrix4x4.Identity;
                        if (pose is not null && i < pose.keyframes.Count)
                        {
                            var p = pose.keyframes[i];
                            frame = Matrix4x4.CreateScale(p.scale) * Matrix4x4.CreateFromQuaternion(p.rot) * Matrix4x4.CreateTranslation(p.offset);
                            if (i < setup.bones.Count && setup.bones[i].parentIndex < frames.Count) frame *= frames[(int)setup.bones[i].parentIndex];
                        }
                        frames.Add(frame);
                        foreach (var t in Model(setup.meshes[i].id, depth + 1)) result.Add(Transform(t, frame));
                    }
                    break;
                case 6:
                    var triangles = ReadMesh(_portal.readFileBytes(new DataId(id)), id);
                    if (triangles is not null) result.AddRange(triangles);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or KeyNotFoundException or NullReferenceException) { }
        return _models[id] = result.ToArray();
    }

    /// <summary>Strict CCellMesh decoding: render data, collision polygons/trees, portal polygons and mesh-info id.</summary>
    internal static Triangle[]? ReadMesh(byte[] bytes, uint expected) => ReadMesh(bytes, expected, out _);

    /// <param name="doorways">Each of a room mesh's portal polygons (its doorways), their corners in the mesh's own frame.</param>
    internal static Triangle[]? ReadMesh(byte[] bytes, uint expected, out Vector3[][] doorways)
    {
        doorways = [];
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes));
            uint W() => r.ReadUInt32();
            int Count(int minimum)
            {
                var n = W();
                if (n > 65536 || (long)n * minimum > r.BaseStream.Length - r.BaseStream.Position) throw new InvalidDataException();
                return (int)n;
            }
            void Skip(int n) { if (n < 0 || r.ReadBytes(n).Length != n) throw new InvalidDataException(); }
            void Align() { while (r.BaseStream.Position % 4 != 0) r.ReadByte(); }
            Vector3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (W() != expected) return null;
            W(); Skip(Count(4) * 4);
            var format = W();
            var stride = new VertexFormatInfo(format).vertexSize;
            if ((format & 2) == 0 || stride is < 12 or > 512) return null;
            var count = Count((int)stride);
            var vertices = new Vector3[count];
            for (var i = 0; i < count; i++)
            {
                vertices[i] = V(); Skip((int)stride - 12);
                if (!float.IsFinite(vertices[i].LengthSquared())) return null;
            }
            Align(); Skip(40); // box and sphere
            var degrades = Count(12);
            for (var i = 0; i < degrades; i++)
            {
                W(); W(); var fragments = Count(8);
                for (var f = 0; f < fragments; f++) { W(); Skip(Count(2) * 2); Align(); }
            }
            ushort[][] Polygons()
            {
                var n = Count(4); var polygons = new ushort[n][];
                for (var i = 0; i < n; i++)
                {
                    r.ReadUInt16(); var points = r.ReadUInt16();
                    if (points > 4096) throw new InvalidDataException();
                    polygons[i] = new ushort[points];
                    for (var j = 0; j < points; j++)
                    {
                        var index = r.ReadUInt16(); if (index >= vertices.Length) throw new InvalidDataException();
                        polygons[i][j] = index;
                    }
                    Align();
                }
                return polygons;
            }
            void Tree(bool physics, int polygons, int depth = 0)
            {
                if (depth > 128) throw new InvalidDataException();
                var tag = W();
                if (tag == 0x4C454146 && physics)
                {
                    W(); Skip(16); var n = Count(2);
                    for (var i = 0; i < n; i++) if (r.ReadUInt16() >= polygons) throw new InvalidDataException();
                    Align(); return;
                }
                if (tag is not (0x4C454146 or 0x42502D4E or 0x42502D2D or 0x422D2D4E or 0x4250464C)) throw new InvalidDataException();
                Skip(16);
                if (tag is 0x42502D4E or 0x42502D2D) Tree(physics, polygons, depth + 1);
                if (tag is 0x42502D4E or 0x422D2D4E) Tree(physics, polygons, depth + 1);
                if (physics) Skip(16);
            }
            var render = Polygons();
            if (render.Length > 0) Tree(true, render.Length);
            var collision = Polygons();
            if (W() != 0) Tree(true, collision.Length);
            var portals = new HashSet<int>();
            if (expected >> 24 == 1)
            {
                Tree(false, 0);
                var portalCount = Count(20);
                for (var i = 0; i < portalCount; i++)
                {
                    r.ReadUInt16(); var slot = r.ReadUInt16();
                    if (slot >= collision.Length) throw new InvalidDataException();
                    portals.Add(slot); Skip(16);
                }
                W();
            }
            if (r.BaseStream.Position != r.BaseStream.Length) return null;
            doorways = portals.Where(i => collision[i].Length >= 3).Select(i => collision[i].Select(v => vertices[v]).ToArray()).ToArray();
            var triangles = new List<Triangle>();
            for (var i = 0; i < collision.Length; i++)
            {
                if (portals.Contains(i)) continue;
                var polygon = collision[i];
                for (var j = 1; j + 1 < polygon.Length; j++)
                    triangles.Add(new(vertices[polygon[0]], vertices[polygon[j]], vertices[polygon[j + 1]]));
            }
            return triangles.ToArray();
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or ArgumentException or OverflowException) { return null; }
    }
}
