namespace MODAC2.Server;

/// <summary>
/// How outdoor positions are laid out in the 2002 world: a landblock (the cell id's top 16 bits) is 160 m square and split
/// into 8 × 8 cells of 20 m; an outdoor position's x and y are metres from the landblock's corner, and its cell number is
/// floor(x/20)·8 + floor(y/20) + 1 (1 to 64). This was checked against every outdoor position in a real session's log and
/// 11,272 of the 11,275 outdoor placements in the world data. Cells 0x100 and up are indoor rooms; the rooms of one
/// landblock (a dungeon) share its frame, so they can be measured against each other (see <see cref="DungeonCells"/>).
/// </summary>
internal static class OutdoorGrid
{
    public const float Block = 160f, CellSize = 20f;

    public static bool IsOutdoor(uint cell) => (cell & 0xFFFF) is > 0 and <= 64;

    /// <summary>An indoor room: a dungeon's or a building's (cell number 0x100 and up).</summary>
    public static bool IsIndoor(uint cell) => (cell & 0xFFFF) >= 0x100;

    /// <summary>Both cells are rooms of the same dungeon: indoor cells of one landblock, which share its frame.</summary>
    public static bool SameDungeon(uint a, uint b) => IsIndoor(a) && IsIndoor(b) && a >> 16 == b >> 16;

    /// <summary>The outdoor cell of a landblock (its top 16 bits) that contains (x, y), x and y within 0–160.</summary>
    public static uint CellAt(uint landblock, float x, float y) =>
        (landblock << 16) | (uint)(Math.Clamp((int)MathF.Floor(x / CellSize), 0, 7) * 8 + Math.Clamp((int)MathF.Floor(y / CellSize), 0, 7) + 1);

    /// <summary>
    /// A position moved by (dx, dy) metres, named by the cell (and landblock) it lands in. Indoors the cell stays as it is.
    /// </summary>
    public static (uint Cell, float X, float Y) Offset(uint cell, float x, float y, float dx, float dy)
    {
        x += dx; y += dy;
        if (!IsOutdoor(cell)) return (cell, x, y);
        int bx = (int)(cell >> 24), by = (int)((cell >> 16) & 255);
        while (x < 0) { x += Block; bx--; }
        while (x >= Block) { x -= Block; bx++; }
        while (y < 0) { y += Block; by--; }
        while (y >= Block) { y -= Block; by++; }
        bx = Math.Clamp(bx, 0, 255); by = Math.Clamp(by, 0, 255);
        return (CellAt((uint)((bx << 8) | by), x, y), x, y);
    }

    /// <summary>
    /// How near its target an indoor step must end to be in the target's room. The server knows the rooms' doorways and
    /// sight lines but not their walls, so a creature keeps the room it started in until it is this close to a player (in
    /// reach of an attack, which starts at 4 m) or to home.
    /// </summary>
    public const float RoomReach = 4.5f;

    /// <summary>
    /// One step of at most <paramref name="step"/> metres from a position towards another, over the ground. Outdoors the step
    /// may cross into other cells and landblocks, and the result names the cell it ends in; its height moves in proportion.
    /// Indoors the step may go towards another room of the same dungeon (its rooms share the landblock's frame), keeping
    /// its own room until it ends within <see cref="RoomReach"/> of the target. Between indoors and outdoors, or into
    /// another dungeon, there is no step. Null when there is nowhere to go (already there, or the target cannot be reached
    /// this way). DX and DY are the step's direction over the ground.
    /// </summary>
    public static (uint Cell, float X, float Y, float Z, float DX, float DY)? Step(
        uint fromCell, float fromX, float fromY, float fromZ, uint toCell, float toX, float toY, float toZ, float step)
    {
        float dx, dy;
        var outdoors = IsOutdoor(fromCell) && IsOutdoor(toCell);
        if (outdoors)
        {
            dx = toX - fromX + ((int)(toCell >> 24) - (int)(fromCell >> 24)) * Block;
            dy = toY - fromY + ((int)((toCell >> 16) & 255) - (int)((fromCell >> 16) & 255)) * Block;
        }
        else if (fromCell == toCell || SameDungeon(fromCell, toCell)) { dx = toX - fromX; dy = toY - fromY; }
        else return null;
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance <= 0.05f || !float.IsFinite(distance) || !(step > 0)) return null;
        var share = Math.Min(step, distance) / distance;
        var x = fromX + dx * share; var y = fromY + dy * share; var z = fromZ + (toZ - fromZ) * share;
        if (!outdoors)
        {
            var left = MathF.Sqrt((toX - x) * (toX - x) + (toY - y) * (toY - y) + (toZ - z) * (toZ - z));
            return (left <= RoomReach ? toCell : fromCell, x, y, z, dx, dy);
        }
        int bx = (int)(fromCell >> 24), by = (int)((fromCell >> 16) & 255);
        while (x < 0) { x += Block; bx--; }
        while (x >= Block) { x -= Block; bx++; }
        while (y < 0) { y += Block; by--; }
        while (y >= Block) { y -= Block; by++; }
        if (bx is < 0 or > 255 || by is < 0 or > 255) return null; // the edge of the world
        return (CellAt((uint)((bx << 8) | by), x, y), x, y, z, dx, dy);
    }
}
