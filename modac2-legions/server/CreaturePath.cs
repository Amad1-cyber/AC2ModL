// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// One step of a creature's walk (a chase, the walk home, a raid): towards its target over the ground. Outdoors the step does
/// not pass through a wall, building, rock or tree (the landscape models' collision polygons, at eye height as
/// <see cref="SurfacePlacement.OutdoorSight"/> judges them); a creature that meets one goes round it, trying steps turned
/// further and further from the straight line (35, 70 and 105 degrees to either side) and keeping to the side it turned to
/// while it is still blocked, so it follows the obstacle instead of swinging back and forth. When none of these steps has a
/// clear path, the creature holds position.
/// Indoors, steps follow clear room geometry and change rooms only through a doorway the two rooms share: a creature
/// whose target is in another room walks to the doorway on the way there (fewest doorways), through it, and on.
/// </summary>
internal static class CreaturePath
{
    /// <summary>The 2002 heading byte (0-255, a turn) of a direction over the ground.</summary>
    public static byte HeadingOf(float dx, float dy)
    {
        var value = (int)MathF.Round(MathF.Atan2(dx, dy) * 255 / (2 * MathF.PI));
        return (byte)((value % 256 + 256) % 256);
    }

    /// <param name="detourSide">The side the walker last turned to (1 left, -1 right, 0 none); updated.</param>
    /// <returns>Where the step ends, standing on a surface, and the heading it faces; null when there is no step at all.</returns>
    /// <summary>How near (m, over the ground) to where it goes through a doorway a walker heads on through it.</summary>
    internal const float DoorwayZone = 1.5f;

    /// <summary>
    /// Where a walker heads next. Outdoors, and indoors within one room, the target itself. Indoors in another room of the
    /// dungeon: the way into the next room on the shortest way there (<see cref="DungeonCells.NextRoom"/>,
    /// <see cref="SurfacePlacement.Doorway"/>): first where one stands to go through it (up the stairs to an opening in the
    /// ceiling, say), then, within <see cref="DoorwayZone"/> of that or already nearer the far side, the next room's floor
    /// beyond it. A way through further above or below than a 45-degree slope from here (a cavern's floor far beneath its
    /// doorways) is none: then, and when the rooms' records give no way through, the target itself, as before.
    /// </summary>
    internal static Placement Waypoint(SurfacePlacement surfaces, DungeonCells dungeons, Placement start, Placement target)
    {
        if (start.Cell == target.Cell || !OutdoorGrid.SameDungeon(start.Cell, target.Cell)) return target;
        if (dungeons.NextRoom(start.Cell, target.Cell) is not { } next || surfaces.Doorway(start.Cell, next) is not { } way) return target;
        static float Across(Placement p, System.Numerics.Vector3 v) => MathF.Sqrt((v.X - p.X) * (v.X - p.X) + (v.Y - p.Y) * (v.Y - p.Y));
        var toApproach = Across(start, way.Approach);
        if (MathF.Abs(way.Approach.Z - start.Z) > 2.5f + toApproach) return target;
        var span = MathF.Sqrt((way.Through.X - way.Approach.X) * (way.Through.X - way.Approach.X) + (way.Through.Y - way.Approach.Y) * (way.Through.Y - way.Approach.Y));
        if (toApproach <= DoorwayZone || Across(start, way.Through) < span)
            return new Placement(next, way.Through.X, way.Through.Y, way.Through.Z, target.Heading);
        return new Placement(start.Cell, way.Approach.X, way.Approach.Y, way.Approach.Z, target.Heading);
    }

    /// <summary>How a chase indoors is getting on: the nearest it has come, and the steps since it last got nearer.</summary>
    public sealed class Progress
    {
        public float Nearest = float.PositiveInfinity;
        public int Stalled;
    }

    /// <summary>Steps (half a second each in a chase) without getting nearer before going straight on.</summary>
    internal const int StallSteps = 20;

    /// <param name="chase">
    /// A chase, with how it is getting on: indoors, when no step keeps clear of the rooms' walls and doorways, or when the
    /// walk has come no nearer for <see cref="StallSteps"/> steps (a shaft, floors stacked a metre apart, which the rooms'
    /// polygons do not resolve), the straight step towards the target, grounded, as before 1.0.00, so a creature never stands
    /// frozen or paces before someone fighting it (whether the chase goes on at all is the chase's to decide, SceneGameplay).
    /// Null: an ordinary walk.
    /// </param>
    public static (Placement At, byte Heading)? Step(SurfacePlacement surfaces, DungeonCells dungeons, Placement start, Placement target,
        float maximumStep, ref int detourSide, Progress? chase)
    {
        var indoors = !OutdoorGrid.IsOutdoor(start.Cell);
        if (chase is not null && indoors)
        {
            var distance = MathF.Sqrt((target.X - start.X) * (target.X - start.X) + (target.Y - start.Y) * (target.Y - start.Y) +
                                      (target.Z - start.Z) * (target.Z - start.Z));
            // Only coming nearer counts: a walk passing from room to room without getting anywhere goes straight on in the end.
            if (distance < chase.Nearest - 0.25f) { chase.Nearest = distance; chase.Stalled = 0; }
            else chase.Stalled++;
        }
        var straight = chase is not null && indoors && OutdoorGrid.SameDungeon(start.Cell, target.Cell);
        // A chase takes the doorways only when every one on the way can be walked through; else it would only lead it astray.
        var routed = !straight || chase!.Stalled < StallSteps && Walkable(surfaces, dungeons, start.Cell, target.Cell);
        if (routed && Step(surfaces, dungeons, start, target, maximumStep, ref detourSide) is { } step) return step;
        if (!straight) return null;
        if (OutdoorGrid.Step(start.Cell, start.X, start.Y, start.Z, target.Cell, target.X, target.Y, target.Z, maximumStep) is not { } next ||
            surfaces.Ground(start with { Cell = next.Cell, X = next.X, Y = next.Y, Z = next.Z }) is not { } stood) return null;
        detourSide = 0;
        return (stood, HeadingOf(next.DX, next.DY));
    }

    /// <summary>Whether every doorway on the shortest way between two rooms has floor at its sill on both sides (same room: yes).</summary>
    internal static bool Walkable(SurfacePlacement surfaces, DungeonCells dungeons, uint from, uint to)
    {
        for (var hops = 0; from != to; hops++)
        {
            if (hops > 32 || dungeons.NextRoom(from, to) is not { } next || surfaces.Doorway(from, next) is null) return false;
            from = next;
        }
        return true;
    }

    public static (Placement At, byte Heading)? Step(SurfacePlacement surfaces, DungeonCells dungeons, Placement start, Placement target,
        float maximumStep, ref int detourSide)
    {
        target = Waypoint(surfaces, dungeons, start, target);
        if (OutdoorGrid.Step(start.Cell, start.X, start.Y, start.Z, target.Cell, target.X, target.Y, target.Z, maximumStep) is not { } next)
            return null;
        var outdoors = OutdoorGrid.IsOutdoor(start.Cell) && OutdoorGrid.IsOutdoor(next.Cell);
        Placement? Open(uint cell, float x, float y, float z, byte facing)
        {
            if (surfaces.Ground(start with { Cell = cell, X = x, Y = y, Z = z, Heading = facing }) is not { } standing) return null;
            if (!outdoors && standing.Cell != start.Cell && !dungeons.SharesDoorway(start.Cell, standing.Cell)) return null;
            return surfaces.CreatureSight(start, standing) ? standing : null;
        }
        var heading = HeadingOf(next.DX, next.DY);
        if (Open(next.Cell, next.X, next.Y, next.Z, heading) is { } straight) { detourSide = 0; return (straight, heading); }
        var length = MathF.Sqrt(next.DX * next.DX + next.DY * next.DY);
        if (length <= 0.05f) return null;
        var stride = Math.Min(maximumStep, length);
        float ux = next.DX / length, uy = next.DY / length;
        // Not yet going round: the smallest turn to either side. Already going round: every turn to that side first.
        var keep = (float)detourSide;
        var turns = keep == 0 ? new[] { 35f, -35f, 70f, -70f, 105f, -105f }
            : new[] { 35f * keep, 70f * keep, 105f * keep, -35f * keep, -70f * keep, -105f * keep };
        foreach (var degrees in turns)
        {
            var turn = degrees * MathF.PI / 180;
            float rx = ux * MathF.Cos(turn) - uy * MathF.Sin(turn), ry = ux * MathF.Sin(turn) + uy * MathF.Cos(turn);
            var (cell, x, y) = OutdoorGrid.Offset(start.Cell, start.X, start.Y, rx * stride, ry * stride);
            var facing = HeadingOf(rx, ry);
            if (Open(cell, x, y, start.Z, facing) is not { } around) continue;
            detourSide = degrees > 0 ? 1 : -1;
            return (around, facing);
        }
        return null;
    }
}
