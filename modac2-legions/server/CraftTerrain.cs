// SPDX-License-Identifier: AGPL-3.0-only
// The landblock layout is the one TerrainGround reads (both record headers checked on the installed 2002 DATs).
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// World Craft's land map (0.4.44, your "make the land of climate editing like ACME world editor AC1", the 1.0.00 list's
/// "World Craft's actual land/terrain map beneath placements"): every landblock's 17 x 17 heights and terrain types, read
/// from the installed cell_1.dat and written once to <c>editor-runtime\terrain.bin</c> for the editor to draw under the
/// placements. It is written again only when the world's data changes (its size or time).
/// </summary>
/// <remarks>
/// terrain.bin ("WCT2" for subdiv 2 / 10 m, or "WCT3" + byte subdiv before the table for finer grids):
/// the lattice's 256 heights (float32, metres), a uint32 block count, then per block: uint16 key
/// (x &lt;&lt; 8 | y) and a byte: 0 for a uniform block (one height index and one terrain type follow), 1 for a full one
/// (Side*Side height indices, then Side*Side terrain types). Vertex i = column * Side + row, row 0 to the south.
/// </remarks>
internal static class CraftTerrain
{
    public static string Write(string gameDirectory, string runtimeFolder)
    {
        var cellPath = Path.Combine(gameDirectory, "cell_1.dat");
        var portalPath = Path.Combine(gameDirectory, "portal.dat");
        var target = Path.Combine(runtimeFolder, "terrain.bin");
        var stampPath = Path.Combine(runtimeFolder, "terrain.stamp");
        var cellInfo = new FileInfo(cellPath);
        if (!cellInfo.Exists || !File.Exists(portalPath)) return "World Craft land map: the world's cell_1.dat or portal.dat is missing; the map shows placements only.";

        using var portal = new DatReader(portalPath);
        using var cells = new DatReader(cellPath);
        var lattice = portal.readFileBytes(new DataId(0x36000000));
        if (lattice.Length != 1076 || BitConverter.ToUInt32(lattice, 0) != 0x36000000)
            return "World Craft land map: the landscape lattice has an unknown layout; the map shows placements only.";
        var subdiv = (int)BitConverter.ToUInt32(lattice, 12);
        if (subdiv is not (2 or 4))
            return "World Craft land map: the landscape subdivision is unsupported; the map shows placements only.";
        var side = 8 * subdiv + 1;
        var vertices = side * side;
        var recordLength = (16 + vertices + 4 + vertices * 4 + 3) & ~3;
        var infoOffset = 16 + vertices + 4;
        var stamp = $"WCT{subdiv}:{cellInfo.Length}:{cellInfo.LastWriteTimeUtc.Ticks}";
        if (File.Exists(target) && File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp)
            return "World Craft land map: up to date.";
        var bits = BitConverter.ToUInt32(lattice, 28);
        var mask = bits is 0 or > 32 ? 0xFFu : uint.MaxValue >> (32 - (int)bits);

        var blocks = cells.dids.Select(d => d.id).Where(id => (id & 0xFFFF) == 0xFFFF).Order().ToArray();
        var temporary = target + ".tmp";
        int full = 0, uniform = 0;
        var heights = new byte[vertices]; var types = new byte[vertices];
        using (var file = new BinaryWriter(File.Create(temporary)))
        {
            if (subdiv == 2) file.Write("WCT2"u8);
            else { file.Write("WCT3"u8); file.Write((byte)subdiv); }
            for (var i = 0; i < 256; i++) file.Write(BitConverter.ToSingle(lattice, 52 + i * 4));
            var countPos = (int)file.BaseStream.Position;
            file.Write(0u); // the block count, filled in below
            foreach (var id in blocks)
            {
                byte[] bytes;
                try { bytes = cells.readFileBytes(new DataId(id)); }
                catch (Exception ex) when (ex is IOException or ArgumentException or KeyNotFoundException) { continue; }
                if (bytes.Length != recordLength || BitConverter.ToUInt32(bytes, 0) != id || BitConverter.ToUInt32(bytes, 12) != vertices ||
                    BitConverter.ToUInt32(bytes, 16 + vertices) != vertices) continue;
                Array.Copy(bytes, 16, heights, 0, vertices);
                for (var i = 0; i < vertices; i++) types[i] = (byte)Math.Min(255u, BitConverter.ToUInt32(bytes, infoOffset + i * 4) & mask);
                file.Write((ushort)(id >> 16));
                if (heights.All(h => h == heights[0]) && types.All(t => t == types[0]))
                { file.Write((byte)0); file.Write(heights[0]); file.Write(types[0]); uniform++; }
                else { file.Write((byte)1); file.Write(heights); file.Write(types); full++; }
            }
            file.Seek(countPos, SeekOrigin.Begin);
            file.Write((uint)(full + uniform));
        }
        File.Move(temporary, target, overwrite: true);
        File.WriteAllText(stampPath, stamp);
        return $"World Craft land map: {full + uniform} landblocks ({full} with relief, {uniform} uniform, {subdiv * 8 + 1}x{subdiv * 8 + 1}) written for the editor.";
    }
}
