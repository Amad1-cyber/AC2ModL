using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// The world's landscape in 3D (World Craft 0.5.4): the heights and terrain types the server reads from the world's cell_1.dat into
/// editor-runtime\terrain.bin ("WCT2", server\CraftTerrain.cs). A landblock is 160 m square with 17 x 17 vertices 10 m apart; vertex
/// i = column * 17 + row, row 0 to the south; a height is an index into the landscape's 256-height table.
/// </summary>
internal sealed class Terrain
{
    public const double Block = 160;
    public int Subdiv { get; }
    public int Cells { get; }
    public int Side { get; }
    public int Vertices { get; }
    public double Spacing { get; }
    public int LastVertex => 256 * Cells;
    private const byte CaveMouth = 0x1E;
    private static readonly (float At, Color C)[] HeightColours = [(0f, Color.FromRgb(52, 96, 50)), (0.3f, Color.FromRgb(110, 124, 62)),
        (0.55f, Color.FromRgb(128, 104, 72)), (0.8f, Color.FromRgb(156, 152, 146)), (1f, Color.FromRgb(236, 236, 240))];
    private readonly float[] _table;
    private readonly Dictionary<ushort, (byte[] Heights, byte[] Types)> _relief = new();
    private readonly Dictionary<ushort, (byte Height, byte Type)> _uniform = new();
    private readonly float _low, _high, _sea;
    public IReadOnlyDictionary<int, CraftLandVertex>? Edits { get; set; }

    public int Blocks => _relief.Count + _uniform.Count;
    public IEnumerable<ushort> Keys => _relief.Keys.Concat(_uniform.Keys);
    public float SeaLevel => float.IsFinite(_sea) ? _sea : _low;

    private Terrain(int subdiv, float[] table, BinaryReader r, uint count)
    {
        Subdiv = subdiv;
        Cells = 8 * subdiv;
        Side = Cells + 1;
        Vertices = Side * Side;
        Spacing = Block / Cells;
        _table = table;
        for (var n = 0; n < count; n++)
        {
            var key = r.ReadUInt16();
            if (r.ReadByte() == 0) _uniform[key] = (r.ReadByte(), r.ReadByte());
            else _relief[key] = (r.ReadBytes(Vertices), r.ReadBytes(Vertices));
        }
        var used = _relief.Values.SelectMany(b => b.Heights).Concat(_uniform.Values.Select(u => u.Height)).Distinct().Select(i => _table[i]).ToArray();
        _low = used.Length > 0 ? used.Min() : 0; _high = used.Length > 0 ? used.Max() : 1;
        if (_high - _low < 1) _high = _low + 1;
        _sea = _uniform.Count > 0 && _uniform.Values.GroupBy(u => u.Height).OrderByDescending(g => g.Count()).First().Key is var common &&
               _table[common] <= _low + (_high - _low) * 0.05f ? _table[common] : float.NegativeInfinity;
    }

    /// <summary>Reads terrain.bin; null when it is missing or not the server's format.</summary>
    public static Terrain? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var r = new BinaryReader(File.OpenRead(path));
            var magic = r.ReadBytes(4);
            int subdiv;
            if (magic.AsSpan().SequenceEqual("WCT2"u8)) subdiv = 2;
            else if (magic.AsSpan().SequenceEqual("WCT3"u8)) subdiv = r.ReadByte();
            else return null;
            if (subdiv is not (2 or 4)) return null;
            var table = new float[256];
            for (var i = 0; i < 256; i++) table[i] = r.ReadSingle();
            var count = r.ReadUInt32();
            return count > 65536 ? null : new Terrain(subdiv, table, r, count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException) { return null; }
    }

    public bool Has(ushort key) => _relief.ContainsKey(key) || _uniform.ContainsKey(key);

    /// <summary>The height of one vertex of a landblock, or null where the world has no land.</summary>
    public float? Vertex(ushort key, int column, int row)
    {
        if (Has(key) && EditAt(key, column, row).Height is { } index) return _table[index];
        if (_relief.TryGetValue(key, out var block)) return _table[block.Heights[column * Side + row]];
        if (_uniform.TryGetValue(key, out var flat)) return _table[flat.Height];
        return null;
    }

    public byte Type(ushort key, int column, int row) =>
        EditAt(key, column, row).Material ?? (_relief.TryGetValue(key, out var block) ? block.Types[column * Side + row] :
            _uniform.TryGetValue(key, out var flat) ? flat.Type : (byte)0);

    private CraftLandVertex EditAt(ushort key, int column, int row) =>
        Edits?.GetValueOrDefault(CraftLandVertex.Key((key >> 8) * Cells + column, (key & 255) * Cells + row, Subdiv)) ?? default;

    public float? HeightAtVertex(int x, int y)
    {
        if (x < 0 || x > LastVertex || y < 0 || y > LastVertex) return null;
        var bx = Math.Min(255, x / Cells);
        var by = Math.Min(255, y / Cells);
        for (var ix = bx; ix >= Math.Max(0, (x - 1) / Cells); ix--)
            for (var iy = by; iy >= Math.Max(0, (y - 1) / Cells); iy--)
                if (Vertex((ushort)(ix << 8 | iy), x - ix * Cells, y - iy * Cells) is { } height) return height;
        return null;
    }

    public byte ClosestHeight(double metres)
    {
        var best = 0;
        for (var i = 1; i < _table.Length; i++)
            if (Math.Abs(_table[i] - metres) < Math.Abs(_table[best] - metres)) best = i;
        return (byte)best;
    }

    /// <summary>The ground height at a world position (metres east and north of the map's corner), bilinear between vertices.</summary>
    public double? Ground(double worldX, double worldY)
        => SampleHeight(worldX, worldY, matchMesh: false);

    public double? SurfaceHeight(double worldX, double worldY)
        => SampleHeight(worldX, worldY, matchMesh: true);

    public double? PortalLandingHeight(double worldX, double worldY)
        => SampleHeight(worldX, worldY, matchMesh: true, portalLanding: true);

    private double? SampleHeight(double worldX, double worldY, bool matchMesh, bool portalLanding = false)
    {
        if (worldX < 0 || worldY < 0) return null;
        var bx = (int)(worldX / Block); var by = (int)(worldY / Block);
        if (bx > 255 || by > 255) return null;
        var key = (ushort)((bx << 8) | by);
        if (!Has(key)) return null;
        var lx = (worldX - bx * Block) / Spacing; var ly = (worldY - by * Block) / Spacing;
        var c = Math.Clamp((int)lx, 0, Side - 2); var r = Math.Clamp((int)ly, 0, Side - 2);
        double fx = lx - c, fy = ly - r;
        double h00 = Vertex(key, c, r)!.Value, h10 = Vertex(key, c + 1, r)!.Value, h01 = Vertex(key, c, r + 1)!.Value, h11 = Vertex(key, c + 1, r + 1)!.Value;
        if (portalLanding)
            return WalkableHeight(key, c, r, fx, fy, h00, h10, h01, h11);
        if (matchMesh) return fx >= fy ? h00 * (1 - fx) + h10 * (fx - fy) + h11 * fy :
            h00 * (1 - fy) + h01 * (fy - fx) + h11 * fx;
        return h00 * (1 - fx) * (1 - fy) + h10 * fx * (1 - fy) + h01 * (1 - fx) * fy + h11 * fx * fy;
    }

    // Match the server's native terrain triangles and walkable slope limit for portal destinations.
    private double? WalkableHeight(ushort key, int c, int r, double u, double v, double h00, double h10, double h01, double h11)
    {
        if (Type(key, c, r) == CaveMouth || Type(key, c + 1, r) == CaveMouth ||
            Type(key, c, r + 1) == CaveMouth || Type(key, c + 1, r + 1) == CaveMouth)
            return null;

        uint gx = (uint)((key >> 8) * Cells + c), gy = (uint)((key & 255) * Cells + r);
        var seed = unchecked((gy * gx * gx * 0x39557FCF - 0x4A6506DB) * gy - gx * 0x6B3C5F11 + 0xAE226CEB);
        double height, dx, dy;
        if ((seed & 0x80000000) != 0)
        {
            (dx, dy) = u >= v ? (h10 - h00, h11 - h10) : (h11 - h01, h01 - h00);
            height = h00 + dx * u + dy * v;
        }
        else if (u + v <= 1)
        {
            (dx, dy) = (h10 - h00, h01 - h00);
            height = h00 + dx * u + dy * v;
        }
        else
        {
            (dx, dy) = (h11 - h01, h11 - h10);
            height = h11 - dx * (1 - u) - dy * (1 - v);
        }
        var maxRise = Spacing * Math.Tan(55 * Math.PI / 180);
        return height > _sea && dx * dx + dy * dy <= maxRise * maxRise ? height : null;
    }

    /// <summary>The colour of a vertex: height tint, the terrain type's faint hue, water and cave mouths (as the 2D map drew it).</summary>
    public Color Shade(float height, byte type)
    {
        if (type == CaveMouth) return Color.FromRgb(120, 30, 30);
        if (height <= _sea) return Color.FromRgb(28, 64, 110);
        var t = Math.Clamp((height - _low) / (_high - _low), 0, 1);
        var stops = HeightColours;
        var i = 1; while (i < stops.Length - 1 && t > stops[i].At) i++;
        var f = (t - stops[i - 1].At) / (stops[i].At - stops[i - 1].At);
        float R = stops[i - 1].C.R + (stops[i].C.R - stops[i - 1].C.R) * f, G = stops[i - 1].C.G + (stops[i].C.G - stops[i - 1].C.G) * f,
              B = stops[i - 1].C.B + (stops[i].C.B - stops[i - 1].C.B) * f;
        var hue = (uint)type * 2654435761u;
        R = R * 0.85f + ((hue >> 8) & 255) * 0.15f; G = G * 0.85f + ((hue >> 16) & 255) * 0.15f; B = B * 0.85f + ((hue >> 24) & 255) * 0.15f;
        return Color.FromRgb((byte)Math.Clamp(R, 0, 255), (byte)Math.Clamp(G, 0, 255), (byte)Math.Clamp(B, 0, 255));
    }

    private Vector3D Normal(ushort key, int c, int r)
    {
        var bx = key >> 8;
        var by = key & 255;
        float Height(int x, int y)
        {
            if (x < 0 && bx > 0 && Vertex((ushort)(key - 256), Side - 2, y) is { } west) return west;
            if (x >= Side && bx < 255 && Vertex((ushort)(key + 256), 1, y) is { } east) return east;
            if (y < 0 && by > 0 && Vertex((ushort)(key - 1), x, Side - 2) is { } south) return south;
            if (y >= Side && by < 255 && Vertex((ushort)(key + 1), x, 1) is { } north) return north;
            return Vertex(key, Math.Clamp(x, 0, Side - 1), Math.Clamp(y, 0, Side - 1))!.Value;
        }
        var normal = new Vector3D(Height(c - 1, r) - Height(c + 1, r), Height(c, r - 1) - Height(c, r + 1), 2 * Spacing);
        normal.Normalize();
        return normal;
    }

    public bool GrassAt(ushort key, int column, int row, TerrainAppearance appearance)
    {
        var normal = Normal(key, column, row);
        return Vertex(key, column, row) > _sea && appearance.GrowsGrass(Type(key, column, row), Math.Sqrt(Math.Max(0, 1 - normal.Z * normal.Z)));
    }

    /// <summary>Bakes a blended texture from the game's repeating terrain layers while retaining the native height grid.</summary>
    public GeometryModel3D? Build(ushort key, double originX, double originY, TerrainAppearance? appearance, bool near, out bool textured)
    {
        textured = false;
        if (!Has(key)) return null;
        double wx = (key >> 8) * Block, wy = (key & 255) * Block;
        double baseX = wx - originX, baseY = wy - originY;
        var mesh = new MeshGeometry3D();
        var positions = new Point3DCollection(Vertices); var normals = new Vector3DCollection(Vertices); var uv = new PointCollection(Vertices);
        var tiles = new TerrainAppearance.Tile?[Vertices];
        var colours = new uint[Vertices];
        for (var c = 0; c < Side; c++)
            for (var r = 0; r < Side; r++)
            {
                var h = Vertex(key, c, r)!.Value;
                var type = Type(key, c, r);
                var normal = Normal(key, c, r);
                positions.Add(new Point3D(baseX + c * Spacing, baseY + r * Spacing, h));
                normals.Add(normal);
                var index = c * Side + r;
                var shade = Shade(h, type);
                colours[index] = (uint)(shade.R << 16 | shade.G << 8 | shade.B);
                tiles[index] = appearance?.Find(type, Math.Sqrt(Math.Max(0, 1 - normal.Z * normal.Z)), h <= _sea);
                textured |= tiles[index] is not null;
            }
        var size = textured ? near ? 513 : 193 : Side;
        for (var c = 0; c < Side; c++)
            for (var r = 0; r < Side; r++)
                uv.Add(new Point((c * (size - 1.0) / (Side - 1) + .5) / size, ((Side - 1 - r) * (size - 1.0) / (Side - 1) + .5) / size));
        var indices = new Int32Collection((Side - 1) * (Side - 1) * 6);
        for (var c = 0; c < Side - 1; c++)
            for (var r = 0; r < Side - 1; r++)
            {
                int a = c * Side + r, b = (c + 1) * Side + r, d = c * Side + r + 1, e = (c + 1) * Side + r + 1;
                indices.Add(a); indices.Add(b); indices.Add(e); indices.Add(a); indices.Add(e); indices.Add(d);
            }
        mesh.Positions = positions; mesh.Normals = normals; mesh.TextureCoordinates = uv; mesh.TriangleIndices = indices; mesh.Freeze();
        var pixels = Bake(size, wx, wy, tiles, colours);
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4); bitmap.Freeze();
        var brush = new ImageBrush(bitmap) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear); brush.Freeze();
        var material = new DiffuseMaterial(brush); material.Freeze();
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material }; model.Freeze();
        return model;
    }

    private static int Blend(uint a, uint b, uint c, uint d, int shift, double u, double v)
    {
        double low = ((a >> shift) & 255) * (1 - u) + ((b >> shift) & 255) * u;
        double high = ((c >> shift) & 255) * (1 - u) + ((d >> shift) & 255) * u;
        return (int)(low * (1 - v) + high * v + .5);
    }

    private byte[] Bake(int size, double worldX, double worldY, TerrainAppearance.Tile?[] tiles, uint[] colours)
    {
        var pixels = new byte[size * size * 4];
        uint Colour(int index, double x, double y) => tiles[index]?.Sample(x, y) ?? colours[index];
        for (var y = 0; y < size; y++)
        {
            var gridY = (size - 1 - y) * (Side - 1.0) / (size - 1);
            var row = Math.Min((int)gridY, Side - 2);
            var v = gridY - row;
            var wy = worldY + gridY * Spacing;
            for (var x = 0; x < size; x++)
            {
                var gridX = x * (Side - 1.0) / (size - 1);
                var col = Math.Min((int)gridX, Side - 2);
                var u = gridX - col;
                var index = col * Side + row;
                var wx = worldX + gridX * Spacing;
                var a = Colour(index, wx, wy);
                var at = (y * size + x) * 4;
                var tile = tiles[index];
                if (tile is not null && ReferenceEquals(tile, tiles[index + Side]) &&
                    ReferenceEquals(tile, tiles[index + 1]) && ReferenceEquals(tile, tiles[index + Side + 1]))
                {
                    pixels[at] = (byte)a;
                    pixels[at + 1] = (byte)(a >> 8);
                    pixels[at + 2] = (byte)(a >> 16);
                }
                else
                {
                    var b = Colour(index + Side, wx, wy);
                    var c = Colour(index + 1, wx, wy);
                    var d = Colour(index + Side + 1, wx, wy);
                    pixels[at] = (byte)Blend(a, b, c, d, 0, u, v);
                    pixels[at + 1] = (byte)Blend(a, b, c, d, 8, u, v);
                    pixels[at + 2] = (byte)Blend(a, b, c, d, 16, u, v);
                }
                pixels[at + 3] = 255;
            }
        }
        return pixels;
    }
}
