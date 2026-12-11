using System.Buffers.Binary;
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal static class TerrainArchive
{
    /// <summary>The game copy's cell_1.dat as it was before land was first put in it; every install starts again from it.</summary>
    public const string Baseline = "cell_1.before-land.backup";

    public static int Export(string game, string output, IReadOnlyDictionary<int, CraftLandVertex> edits) =>
        Export(Path.Combine(game, "cell_1.dat"), Path.Combine(game, "portal.dat"), output, edits);

    /// <summary>
    /// Put land in the game copy (10 December 2026, your "the application is not loading a new world made The Ard … so it goes through
    /// character screen and portal space to the land"): the game draws the land from its own cell_1.dat, never from the server, so a world whose
    /// land was reshaped here shows it only in a game whose cell_1.dat has the same edits. This writes the edits into World Craft 3's COPY of the
    /// Legions game (the climate's copy; the installed game is never edited), always from the copy's original archive (kept the first time as
    /// cell_1.before-land.backup), so installing again replaces the previous land and no edits leaves the original land. Every landblock record is
    /// read back before the archive replaces cell_1.dat. Returns what was done.
    /// </summary>
    public static string Install(string folder, IReadOnlyDictionary<int, CraftLandVertex>? edits, string worldTitle)
    {
        if (ClimateApply.Refusal(folder) is { } why) throw new IOException(why);
        if (ClimateApply.ClientRunningFrom(folder)) throw new IOException("Close the Legions game that runs from this copy first (its archives are open), then put the land in again.");
        var archive = Path.Combine(folder, "cell_1.dat");
        var baseline = Path.Combine(folder, Baseline);
        if (!File.Exists(baseline)) { File.Copy(archive, baseline + ".tmp", true); File.Move(baseline + ".tmp", baseline); }
        var temporary = Path.Combine(folder, $"cell_1.land-{Guid.NewGuid():N}.tmp");
        try
        {
            var blocks = edits is { Count: > 0 } ? Export(baseline, Path.Combine(folder, "portal.dat"), temporary, edits) : 0;
            if (blocks == 0) File.Copy(baseline, temporary);
            File.Move(temporary, archive, true);
            File.WriteAllText(Path.Combine(folder, "world-craft-3-land.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                applied = DateTime.UtcNow, world = worldTitle, editedVertices = edits?.Count ?? 0, landblocks = blocks,
            }, CraftDocument.Json));
            return blocks > 0
                ? $"Land put in the game copy: {edits!.Count:N0} edited vertices in {blocks:N0} landblocks of {worldTitle}, read back and checked ({folder}). " +
                  "Play with this copy (AC2ModL's game folder) to walk on it; every player of this world needs the same land."
                : $"The game copy has its original land again ({folder}).";
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static int Export(string cellPath, string portalPath, string output, IReadOnlyDictionary<int, CraftLandVertex> edits)
    {
        if (edits.Count == 0) throw new InvalidDataException("Make a terrain edit before exporting.");
        if (File.Exists(output)) throw new IOException("Choose a new file. Terrain export requires an unused path.");
        using var source = new DatReader(cellPath);
        using var portal = new DatReader(portalPath);
        var lattice = portal.readFileBytes(new DataId(0x36000000));
        var subdiv = lattice.Length == 1076 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(lattice.AsSpan(12)) : 0;
        var bits = lattice.Length == 1076 ? BinaryPrimitives.ReadUInt32LittleEndian(lattice.AsSpan(28)) : 0;
        if (subdiv is not (2 or 4) || bits is 0 or > 8) throw new InvalidDataException("This archive uses an unsupported terrain material layout.");
        var cells = 8 * subdiv;
        var side = cells + 1;
        var verts = side * side;
        var expectedLength = (16 + verts + 4 + verts * 4 + 3) & ~3;
        var infoOffset = 16 + verts + 4;
        var mask = (1u << (int)bits) - 1;
        var blocks = new Dictionary<DataId, byte[]>();
        foreach (var (key, edit) in edits)
        {
            var (x, y) = CraftLandVertex.Coordinates(key, subdiv);
            var written = false;
            for (var bx = Math.Max(0, (x - 1) / cells); bx <= Math.Min(255, x / cells); bx++)
                for (var by = Math.Max(0, (y - 1) / cells); by <= Math.Min(255, y / cells); by++)
                {
                    var id = new DataId((uint)(bx << 24 | by << 16 | 0xFFFF));
                    if (!source.contains(id)) continue;
                    if (!blocks.TryGetValue(id, out var record))
                    {
                        record = source.readFileBytes(id);
                        if (record.Length != expectedLength || BinaryPrimitives.ReadUInt32LittleEndian(record) != id.id ||
                            BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(12)) != verts ||
                            BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(16 + verts)) != verts)
                            throw new InvalidDataException($"Landblock {id.id >> 16:X4} uses an unsupported terrain record.");
                        blocks.Add(id, record);
                    }
                    var index = (x - cells * bx) * side + y - cells * by;
                    if (edit.Height is { } height) record[16 + index] = height;
                    if (edit.Material is { } type)
                    {
                        if (type > mask) throw new InvalidDataException($"Material {type} is outside the archive's terrain table.");
                        var field = record.AsSpan(infoOffset + index * 4, 4);
                        BinaryPrimitives.WriteUInt32LittleEndian(field, (BinaryPrimitives.ReadUInt32LittleEndian(field) & ~mask) | type);
                    }
                    written = true;
                }
            if (!written) throw new InvalidDataException($"The game's archive has no land at vertex {x}, {y}.");
        }

        var temporary = output + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(cellPath, temporary);
            using (var writer = new NativeDatWriter(temporary, source, append: true))
            {
                foreach (var id in source.dids)
                    if (blocks.TryGetValue(id, out var record)) writer.Add(id.id, record, source.getEntry(id).date);
                    else writer.AddExisting(source.getEntry(id));
                writer.Complete();
            }
            using (var readBack = new DatReader(temporary))
                if (readBack.dids.Count() != source.dids.Count() || source.dids.Any(id => !readBack.contains(id)) ||
                    blocks.Any(p => !readBack.readFileBytes(p.Key).AsSpan().SequenceEqual(p.Value)))
                    throw new InvalidDataException("The exported archive failed its terrain read-back check.");
            File.Move(temporary, output);
            return blocks.Count;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
