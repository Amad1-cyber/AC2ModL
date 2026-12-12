using System.Text.RegularExpressions;
using System.Text.Json;
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal static class PortalDestinations
{
    internal sealed record MapPlace(string Name, double X, double Y);
    internal sealed record Town(string Name, CraftPoint Point);

    public static List<Town> ReadTowns(string? engine)
    {
        if (engine is null) return [];
        var path = Path.Combine(Path.GetDirectoryName(engine)!, "content", "events.json");
        var towns = new List<Town>();
        try
        {
            using var content = JsonDocument.Parse(File.ReadAllText(path));
            if (content.RootElement.ValueKind != JsonValueKind.Object ||
                !content.RootElement.TryGetProperty("towns", out var rows) || rows.ValueKind != JsonValueKind.Array)
                return towns;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object ||
                    !row.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                    name.GetString() is not { Length: > 0 } label ||
                    !row.TryGetProperty("cell", out var cell) || cell.ValueKind != JsonValueKind.String ||
                    cell.GetString() is not { } cellId ||
                    !row.TryGetProperty("x", out var x) || x.ValueKind != JsonValueKind.Number || !x.TryGetSingle(out var east) ||
                    !row.TryGetProperty("y", out var y) || y.ValueKind != JsonValueKind.Number || !y.TryGetSingle(out var north) ||
                    !row.TryGetProperty("z", out var z) || z.ValueKind != JsonValueKind.Number || !z.TryGetSingle(out var height))
                    continue;
                var point = new CraftPoint { Cell = cellId, X = east, Y = north, Z = height };
                try { point.Validate(); }
                catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException) { continue; }
                towns.Add(new Town(label, point));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return towns;
    }

    public static List<MapPlace> ReadMapPlaces(string gameFolder)
    {
        using var portal = NativeModels.OpenArchive(Path.Combine(gameFolder, "portal.dat"));
        using var language = NativeModels.OpenArchive(Path.Combine(gameFolder, "local_English.dat"));
        if (portal is null || language is null) return [];

        var names = new Dictionary<DataId, StringTable?>();
        string Text(DataId id, StringId key)
        {
            for (var depth = 0; depth < 4 && id != DataId.NULL; depth++)
            {
                if (!names.TryGetValue(id, out var table))
                {
                    table = null;
                    try
                    {
                        if (language.contains(id))
                        {
                            using var data = language.getFileReader(id);
                            table = new StringTable(data);
                        }
                    }
                    catch (Exception e) when (NativeModels.CanSkip(e)) { }
                    names[id] = table;
                }
                if (table?.strings.GetValueOrDefault(key) is not { } entry) break;
                if (entry.strings.FirstOrDefault() is { Length: > 0 } text) return text;
                var reference = new DataId(entry.table);
                if (reference == id) break;
                id = reference;
            }
            return "";
        }

        var places = new List<MapPlace>();
        foreach (var id in portal.dids.Where(id => id.id is >= 0x5900F000 and <= 0x59FFFFFF))
        {
            try
            {
                using var data = portal.getFileReader(id);
                var notes = new CMapNoteDesc(data);
                foreach (var row in notes.rows)
                {
                    var name = Regex.Replace(Text(notes.stringTableDid, row.stringId), @"\s*\[[A-Za-z]{1,4}\]", "");
                    name = Regex.Replace(name.Replace('\n', ' ').Replace('\r', ' '), @"\s*\([^()]*\)?\s*$", "");
                    name = Regex.Replace(name, @"\s*\([^()]*\)\s*$", "").Trim();
                    if (name.Length < 3 || name.StartsWith("Gateway", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("Ringway", StringComparison.OrdinalIgnoreCase)) continue;
                    // Map pixels and world metres use the same origin and scale as TeleportGameplay.
                    double x = (100 + (row.x - 1019.0) / 10.04) * 204;
                    double y = (100 + (row.y - 1026.0) / 10) * 204;
                    if (x >= 0 && y >= 0 && x < Terrain.Block * 256 && y < Terrain.Block * 256)
                        places.Add(new MapPlace(name, x, y));
                }
            }
            catch (Exception e) when (NativeModels.CanSkip(e)) { }
        }
        return places.Distinct().ToList();
    }

    public static CraftPoint Ground(double x, double y, double height, byte heading = 0)
    {
        var (cell, localX, localY) = SceneView.CellAt(x, y);
        return new CraftPoint { Cell = cell, X = localX, Y = localY, Z = (float)(height + 0.05), Heading = heading };
    }

    public static CraftPoint? NearMapPoint(Terrain? terrain, double x, double y)
    {
        if (terrain is null) return null;
        if (terrain.PortalLandingHeight(x, y) is { } exact) return Ground(x, y, exact);
        for (var distance = 4; distance <= 64; distance += 4)
            for (var direction = 0; direction < 8; direction++)
            {
                var angle = direction * Math.PI / 4;
                var nearX = x + Math.Cos(angle) * distance;
                var nearY = y + Math.Sin(angle) * distance;
                if (terrain.PortalLandingHeight(nearX, nearY) is { } height)
                    return Ground(nearX, nearY, height);
            }
        return null;
    }

    public static CraftPoint ByPlacement(CraftActor placement, Terrain? terrain)
    {
        if (!SceneView.Outdoor(placement)) return placement.Point;

        var (x, y) = SceneView.WorldOf(placement);
        var angle = placement.Heading * (2 * Math.PI / 255);
        var distance = Math.Clamp(2 * placement.Scale, 2, 5);
        double nearX = x + Math.Sin(angle) * distance, nearY = y + Math.Cos(angle) * distance;
        if (terrain?.PortalLandingHeight(nearX, nearY) is { } ground && Math.Abs(ground - placement.Z) <= 3)
            return Ground(nearX, nearY, ground, (byte)((placement.Heading + 128) & 255));

        // Keep the placement's height on decks, bridges, and other surfaces above the terrain.
        var (cell, localX, localY) = SceneView.CellAt(x, y);
        return new CraftPoint { Cell = cell, X = localX, Y = localY, Z = placement.Z, Heading = placement.Heading };
    }
}
