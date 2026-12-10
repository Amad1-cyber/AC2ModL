// SPDX-License-Identifier: AGPL-3.0-only
// The field names follow AC2RE's CEnvCell; the 2002 layout was read from the installed cell_1.dat (see CLIENT-NOTES-2002.md).
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// The rooms of the dungeons, from the installed cell_1.dat. A dungeon is the indoor cells (0x100 and up) of one landblock;
/// their positions share the landblock's frame (placements lie a median 21 m from their own room's origin, 120 m from the
/// frame's), so two rooms of one dungeon can be measured against each other. Each room's record names the rooms seen from
/// it (its stab list), which stands in for line of sight: a creature notices a player in another room only if it can see
/// that room. The 2002 record is <c>[cell id][origin x y z][rotation w x y z][flags][environment][n doorways, each
/// [polygon][other room | other doorway &lt;&lt; 16]][n visible rooms, u16 each, aligned][n shared rooms, u16 each,
/// aligned]</c>, then the room's static objects (flag 2) and properties (flag 4), which are not needed here.
/// </summary>
internal sealed class DungeonCells
{
    private readonly Dictionary<uint, Room> _rooms = new();

    /// <summary>One room: its origin in the landblock's frame, the rooms its doorways open into and the rooms seen from it.</summary>
    /// <param name="Outside">The room is "seen from outside" (its record's flag 1): a building's room, one walks in from the street.</param>
    internal sealed record Room(uint Cell, float X, float Y, float Z, HashSet<uint> Doorways, HashSet<uint> Visible, bool Outside = false);

    /// <summary>
    /// The rooms one can walk to from the outdoors: a room seen from outside, and every room its doorways lead
    /// on to. They are buildings and cave mouths, not sealed dungeons, whatever else their landblock holds.
    /// </summary>
    public HashSet<uint> OpenToOutdoors()
    {
        var open = _rooms.Values.Where(r => r.Outside).Select(r => r.Cell).ToHashSet();
        var queue = new Queue<uint>(open);
        while (queue.Count > 0)
            foreach (var next in Neighbours(queue.Dequeue()))
                if (open.Add(next)) queue.Enqueue(next);
        return open;
    }

    public int Count => _rooms.Count;

    public static bool IsIndoor(uint cell) => OutdoorGrid.IsIndoor(cell);

    /// <summary>Both cells are rooms of the same dungeon (indoor cells of one landblock).</summary>
    public static bool SameDungeon(uint a, uint b) => OutdoorGrid.SameDungeon(a, b);

    public Room? this[uint cell] => _rooms.GetValueOrDefault(cell);

    /// <summary>Whether <paramref name="to"/> can be seen from <paramref name="from"/>: the same room, or a room of the same
    /// dungeon that the room's record lists as seen from it (either way round).</summary>
    public bool Sees(uint from, uint to)
    {
        if (from == to) return true;
        if (!SameDungeon(from, to)) return false;
        return _rooms.TryGetValue(from, out var room) && room.Visible.Contains(to)
               || _rooms.TryGetValue(to, out var other) && other.Visible.Contains(from);
    }

    /// <summary>Whether the rooms share a direct doorway in either room's record.</summary>
    public bool SharesDoorway(uint from, uint to) => SameDungeon(from, to) &&
        (this[from]?.Doorways.Contains(to) == true || this[to]?.Doorways.Contains(from) == true);

    /// <summary>The most rooms a route search looks through (the largest 2002 dungeons have a few hundred).</summary>
    internal const int RouteSearchLimit = 1024;

    private readonly Dictionary<(uint, uint), uint?> _nextRoom = new();

    /// <summary>
    /// The first room to go into on the shortest way from one room to another of the same dungeon, through doorways only (the
    /// fewest doorways); null when they are the same room, in different dungeons, or no way through is known.
    /// </summary>
    public uint? NextRoom(uint from, uint to)
    {
        if (from == to || !SameDungeon(from, to) || !_rooms.ContainsKey(from) || !_rooms.ContainsKey(to)) return null;
        lock (_nextRoom)
        {
            if (_nextRoom.TryGetValue((from, to), out var known)) return known;
            // Searched from the destination back, so every room on the way learns its next step towards it too.
            var towards = new Dictionary<uint, uint> { [to] = to };
            var queue = new Queue<uint>([to]);
            while (queue.Count > 0 && towards.Count < RouteSearchLimit && !towards.ContainsKey(from))
            {
                var room = queue.Dequeue();
                foreach (var other in Neighbours(room))
                    if (towards.TryAdd(other, room)) queue.Enqueue(other);
            }
            if (_nextRoom.Count > 200_000) _nextRoom.Clear();
            foreach (var (room, step) in towards) if (room != to) _nextRoom[(room, to)] = step;
            return _nextRoom[(from, to)] = towards.TryGetValue(from, out var next) ? next : null;
        }
    }

    /// <summary>
    /// How far every room one can walk to from <paramref name="from"/> is: metres from room to room through the doorways (origin
    /// to origin), the shortest way. Rooms with no way through are left out (a vault's far end is measured so, 0.4.60).
    /// </summary>
    public Dictionary<uint, float> WalkingDistances(uint from)
    {
        var far = new Dictionary<uint, float>();
        if (!_rooms.ContainsKey(from)) return far;
        var queue = new PriorityQueue<uint, float>();
        far[from] = 0; queue.Enqueue(from, 0);
        while (queue.TryDequeue(out var room, out var reached))
        {
            if (reached > far[room]) continue;
            var here = _rooms[room];
            foreach (var next in Neighbours(room))
            {
                var there = _rooms[next];
                var step = reached + MathF.Sqrt((here.X - there.X) * (here.X - there.X) + (here.Y - there.Y) * (here.Y - there.Y) + (here.Z - there.Z) * (here.Z - there.Z));
                if (far.TryGetValue(next, out var known) && known <= step) continue;
                far[next] = step; queue.Enqueue(next, step);
            }
        }
        return far;
    }

    private Dictionary<uint, HashSet<uint>>? _adjacent;

    /// <summary>The rooms a room's doorways open into, named by either room's record (built once, both ways round).</summary>
    private IEnumerable<uint> Neighbours(uint cell)
    {
        if (_adjacent is null)
        {
            var adjacent = new Dictionary<uint, HashSet<uint>>();
            foreach (var room in _rooms.Values)
                foreach (var other in room.Doorways.Where(o => o != room.Cell && _rooms.ContainsKey(o)))
                {
                    (adjacent.TryGetValue(room.Cell, out var a) ? a : adjacent[room.Cell] = new()).Add(other);
                    (adjacent.TryGetValue(other, out var b) ? b : adjacent[other] = new()).Add(room.Cell);
                }
            _adjacent = adjacent;
        }
        return _adjacent.TryGetValue(cell, out var rooms) ? rooms : [];
    }

    /// <summary>Reads every room of the given landblocks (the top 16 bits of a cell id) that the installed data has.</summary>
    public static DungeonCells Load(DatReader cells, IEnumerable<uint> landblocks)
    {
        var wanted = landblocks.ToHashSet();
        var dungeons = new DungeonCells();
        foreach (var id in cells.dids.Where(d => wanted.Contains(d.id >> 16) && IsIndoor(d.id)).Select(d => d.id).ToList())
            if (Read(cells.readFileBytes(new DataId(id)), id) is { } room) dungeons._rooms[id] = room;
        return dungeons;
    }

    /// <summary>One room record in the 2002 layout, or null when it is not laid out that way.</summary>
    internal static Room? Read(byte[] record, uint expectedId)
    {
        try
        {
            using var data = new BinaryReader(new MemoryStream(record));
            if (data.ReadUInt32() != expectedId) return null;
            float x = data.ReadSingle(), y = data.ReadSingle(), z = data.ReadSingle();
            for (var i = 0; i < 4; i++) data.ReadSingle();
            // Flag 1 is "seen from outside": a building's room (0x7CB90125: 0x7; the sealed dungeon room 0x7CB90111: 0x6).
            var outside = (data.ReadUInt32() & 1) != 0; data.ReadUInt32(); // flags, environment
            var block = expectedId & 0xFFFF0000;
            var doorwayCount = data.ReadUInt32();
            if (doorwayCount > 64) return null;
            var doorways = new HashSet<uint>();
            for (var i = 0; i < doorwayCount; i++)
            {
                data.ReadUInt32();
                var other = data.ReadUInt32() & 0xFFFF;
                if (other >= 0x100) doorways.Add(block | other);
            }
            var visibleCount = data.ReadUInt32();
            if (visibleCount > 4096) return null;
            var visible = new HashSet<uint>();
            for (var i = 0; i < visibleCount; i++) visible.Add(block | data.ReadUInt16());
            while (data.BaseStream.Position % 4 != 0) data.ReadByte();
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return null;
            return new Room(expectedId, x, y, z, doorways, visible, outside);
        }
        catch (EndOfStreamException) { return null; }
    }
}
