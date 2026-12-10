// SPDX-License-Identifier: AGPL-3.0-only
// Lattice/triangle sampling adapted from Pyrealium's map_travel.rs; both record headers checked on the installed 2002 DATs.
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>Ground new NPC gathering positions on installed terrain, refusing cave mouths and slopes above 55 degrees.</summary>
internal sealed class TerrainGround
{
    private readonly DatReader _cells;
    private readonly float[] _heights;
    private readonly uint _mask;
    private readonly int _subdiv;
    private readonly Dictionary<uint, byte[]> _blocks = new();
    private bool _frozen;

    internal TerrainGround(DatReader portal, DatReader cells)
    {
        _cells = cells;
        var bytes = portal.readFileBytes(new DataId(0x36000000));
        var subdiv = (int)Word(bytes, 12);
        if (bytes.Length != 1076 || Word(bytes, 0) != 0x36000000 || BitConverter.ToSingle(bytes, 4) != 20 || Word(bytes, 8) != 8 || subdiv is not (2 or 4))
            throw new InvalidDataException("Unsupported installed landscape lattice for NPC gathering places.");
        _subdiv = subdiv;
        _heights = Enumerable.Range(0, 256).Select(i => BitConverter.ToSingle(bytes, 52 + i * 4)).ToArray();
        if (_heights.Any(h => !float.IsFinite(h) || MathF.Abs(h) > 100000)) throw new InvalidDataException("Invalid terrain heights.");
        var bits = Word(bytes, 28);
        if (bits is 0 or > 32) throw new InvalidDataException("Invalid terrain mask.");
        _mask = uint.MaxValue >> (32 - (int)bits);
    }

    internal float? At(uint cell, float x, float y)
    {
        if (!OutdoorGrid.IsOutdoor(cell)) return null;
        var block = (cell & 0xFFFF0000) | 0xFFFF;
        if (!_blocks.TryGetValue(block, out var bytes))
        {
            if (_frozen) return null;
            if (!_cells.contains(new DataId(block))) return null;
            _blocks[block] = bytes = _cells.readFileBytes(new DataId(block));
        }
        return Sample(bytes, block, _heights, _mask, x, y, _subdiv);
    }

    internal void Freeze() => _frozen = true;

    /// <summary>The world's lowest height: land there is water (World Craft draws it so).</summary>
    internal float SeaLevel => _heights.Min();

    /// <summary>Whether a landblock's landscape is known (read at start-up, or since by <see cref="Add"/>).</summary>
    internal bool Has(uint landblock) => _blocks.ContainsKey((landblock << 16) | 0xFFFF);

    /// <summary>A landblock's landscape record read after start-up (the map teleport, 0.4.55); used even after Freeze.</summary>
    internal void Add(uint landblock, byte[] bytes) => _blocks[(landblock << 16) | 0xFFFF] = bytes;

    private static uint Word(byte[] bytes, int at) => BitConverter.ToUInt32(bytes, at);

    internal static float? Sample(byte[] bytes, uint block, float[] heights, uint mask, float px, float py, int subdiv = 2)
    {
        var cells = 8 * subdiv;
        var side = cells + 1;
        var verts = side * side;
        var spacing = 20f / subdiv;
        var recordLength = (16 + verts + 4 + verts * 4 + 3) & ~3;
        var infoOffset = 16 + verts + 4;
        if (bytes.Length != recordLength || Word(bytes, 0) != block || Word(bytes, 12) != verts || Word(bytes, 16 + verts) != verts || heights.Length != 256 ||
            !float.IsFinite(px) || !float.IsFinite(py) || px is < 0 or >= 160 || py is < 0 or >= 160) return null;
        var x = Math.Clamp((int)(px / spacing), 0, cells - 1);
        var y = Math.Clamp((int)(py / spacing), 0, cells - 1);
        var first = x * side + y;
        int[] indices = [first, first + side, first + 1, first + side + 1];
        if (indices.Any(i => (Word(bytes, infoOffset + i * 4) & mask) == 0x1E)) return null;
        var a = heights[bytes[16 + indices[0]]]; var b = heights[bytes[16 + indices[1]]];
        var c = heights[bytes[16 + indices[2]]]; var d = heights[bytes[16 + indices[3]]];
        var gx = (block >> 24) * (uint)cells + (uint)x; var gy = ((block >> 16) & 255) * (uint)cells + (uint)y;
        var seed = unchecked((gy * gx * gx * 0x39557FCF - 0x4A6506DB) * gy - gx * 0x6B3C5F11 + 0xAE226CEB);
        var u = px / spacing - x; var v = py / spacing - y;
        float height, dx, dy;
        if ((seed & 0x80000000) != 0)
        {
            if (u >= v) { height = a + (b - a) * u + (d - b) * v; dx = b - a; dy = d - b; }
            else { height = a + (d - c) * u + (c - a) * v; dx = d - c; dy = c - a; }
        }
        else if (u + v <= 1) { height = a + (b - a) * u + (c - a) * v; dx = b - a; dy = c - a; }
        else { height = d + (c - d) * (1 - u) + (b - d) * (1 - v); dx = d - c; dy = d - b; }
        return float.IsFinite(height) && dx * dx + dy * dy <= spacing * spacing * MathF.Pow(MathF.Tan(55 * MathF.PI / 180), 2) ? height : null;
    }
}
