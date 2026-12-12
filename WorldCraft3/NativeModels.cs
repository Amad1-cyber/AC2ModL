using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AC2RE.Definitions;
using Quaternion = System.Numerics.Quaternion;

namespace WorldCraft3;

/// <summary>Read-only previews of the world's models, using the game folder supplied by its host.</summary>
internal sealed class NativeModels : IDisposable
{
    internal sealed record Part(MeshGeometry3D Mesh, Material Material, Transform3D Transform);
    internal sealed record Scenery(DataId Asset, Matrix4x4 Frame);

    private readonly DatReader _portal;
    private readonly DatReader? _cells;
    private readonly Dictionary<string, uint> _visuals;
    private readonly Dictionary<(DataId, bool), Part[]> _models = new();
    private readonly Dictionary<(DataId, bool), (MeshGeometry3D Mesh, Material Material)[]> _meshes = new();
    private readonly Dictionary<DataId, Material> _materials = new();
    private readonly Dictionary<DataId, BitmapSource?> _textures = new();
    private static readonly Material DefaultMaterial = Paint(Color.FromRgb(160, 156, 145));
    public TerrainAppearance Landscape { get; }

    private NativeModels(DatReader portal, DatReader? cells, Dictionary<string, uint> visuals)
    {
        _portal = portal;
        _cells = cells;
        _visuals = new Dictionary<string, uint>(visuals, StringComparer.OrdinalIgnoreCase);
        try { MasterProperty.loadMasterProperties(portal); }
        catch (Exception ex) when (CanSkip(ex)) { }
        Landscape = new TerrainAppearance(this);
    }

    public static NativeModels? Open(CraftWorld world)
    {
        if (world.GameFolder.Length == 0) return null;
        var visuals = new Dictionary<string, uint>();
        try
        {
            if (File.Exists(world.Visuals))
                visuals = JsonSerializer.Deserialize<Dictionary<string, uint>>(File.ReadAllText(world.Visuals)) ?? new();
        }
        catch (Exception ex) when (ex is JsonException || CanSkip(ex)) { }
        var portal = OpenArchive(Path.Combine(world.GameFolder, "portal.dat"));
        return portal is null ? null : new NativeModels(portal, OpenArchive(Path.Combine(world.GameFolder, "cell_1.dat")), visuals);
    }

    internal static DatReader? OpenArchive(string path)
    {
        AC2Reader? input = null;
        try
        {
            input = new AC2Reader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return new DatReader(input);
        }
        catch (Exception ex) when (CanSkip(ex)) { input?.Dispose(); return null; }
    }

    public void Dispose() { _cells?.Dispose(); _portal.Dispose(); }

    public IReadOnlyList<Part> ForTemplate(string template, bool distant) =>
        _visuals.TryGetValue(template, out var id) ? ForModel(new DataId(id), distant) : [];

    public IReadOnlyList<Part> ForModel(DataId id, bool distant)
    {
        if (_models.TryGetValue((id, distant), out var known)) return known;
        var parts = new List<Part>();
        ReadParts(id, Matrix4x4.Identity, parts, 0, distant);
        return _models[(id, distant)] = parts.ToArray();
    }

    public IReadOnlyList<Scenery> LandScenery(ushort block)
    {
        var id = new DataId((uint)block << 16 | 0xFFFE);
        if (_cells is null || !_cells.contains(id)) return [];
        try
        {
            using var reader = _cells.getFileReader(id);
            var land = new CLandBlockInfo(reader);
            if (land.did != id || reader.BaseStream.Position != reader.BaseStream.Length) return [];
            return land.entities.entities.Where(e => e.type == EntityType.Physics && e.packFlags.HasFlag(EntityDesc.PackFlag.OFFSET))
                .Select(e =>
                {
                    var offset = e.offset;
                    var rotation = new Quaternion(offset.M21, offset.M22, offset.M23, offset.M14);
                    rotation = rotation.LengthSquared() > .0001f ? Quaternion.Normalize(rotation) : Quaternion.Identity;
                    var scale = e.packFlags.HasFlag(EntityDesc.PackFlag.SCALE) ? e.scale : Vector3.One;
                    return new Scenery(e.dataId, Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) *
                        Matrix4x4.CreateTranslation(offset.M11, offset.M12, offset.M13));
                }).ToArray();
        }
        catch (Exception ex) when (CanSkip(ex) || ex is NullReferenceException && MasterProperty.instance is null) { return []; }
    }

    internal static MatrixTransform3D WpfTransform(Matrix4x4 frame)
    {
        var transform = new MatrixTransform3D(new Matrix3D(frame.M11, frame.M12, frame.M13, frame.M14,
            frame.M21, frame.M22, frame.M23, frame.M24, frame.M31, frame.M32, frame.M33, frame.M34,
            frame.M41, frame.M42, frame.M43, frame.M44));
        transform.Freeze();
        return transform;
    }

    internal AC2Reader? OpenRecord(DataId id) => _portal.contains(id) ? _portal.getFileReader(id) : null;

    internal double? StartHeight(uint cell, double x, double y)
    {
        var id = new DataId((cell & 0xFFFF0000) | 0xFFFF);
        if (_cells is null || !_cells.contains(id)) return null;
        using var lattice = OpenRecord(new DataId(0x36000000));
        if (lattice is null || lattice.BaseStream.Length != 1076) return null;
        lattice.BaseStream.Position = 12;
        var subdiv = Math.Clamp(lattice.ReadInt32(), 1, 8);
        var cells = 8 * subdiv;
        var side = cells + 1;
        var spacing = 160.0 / cells;
        lattice.BaseStream.Position = 52;
        var heights = Enumerable.Range(0, 256).Select(_ => lattice.ReadSingle()).ToArray();
        using var reader = _cells.getFileReader(id);
        var data = new CLandBlockData(reader);
        if (data.did != id || data.heights.Count != side * side) return null;
        var u = x / spacing;
        var v = y / spacing;
        var c = Math.Clamp((int)u, 0, cells - 1);
        var r = Math.Clamp((int)v, 0, cells - 1);
        var fx = u - c;
        var fy = v - r;
        double H(int col, int row) => heights[data.heights[col * side + row]];
        var h = H(c, r) * (1 - fx) * (1 - fy) + H(c + 1, r) * fx * (1 - fy) +
            H(c, r + 1) * (1 - fx) * fy + H(c + 1, r + 1) * fx * fy;
        return double.IsFinite(h) ? h : null;
    }

    internal IEnumerable<DataId> SoundRecords => _portal.dids.Where(id => id.id >> 24 == 0x0C);

    internal DataId MaterialTexture(DataId id)
    {
        if (id.id >> 24 == 0x40) return id;
        if (!_portal.contains(id)) return DataId.NULL;
        if (id.id >> 24 == 0x2B)
        {
            // The 6330 render material's layer stages store their texture IDs directly.
            var bytes = _portal.readFileBytes(id);
            for (var at = 4; at + 4 <= bytes.Length; at += 4)
            {
                var candidate = new DataId(BitConverter.ToUInt32(bytes, at));
                if (candidate.id >> 24 == 0x40 && _portal.contains(candidate)) return candidate;
            }
        }
        if (id.id >> 24 == 0x31)
        {
            using var reader = _portal.getFileReader(id);
            var material = new MaterialInstance(reader);
            return DiffuseTexture(Modifiers(material)) is { } diffuse ? diffuse.valTextureDid :
                material.materialDid.id >> 24 is 0x2B or 0x40 ? MaterialTexture(material.materialDid) : DataId.NULL;
        }
        return DataId.NULL;
    }

    private void ReadParts(DataId id, Matrix4x4 frame, List<Part> result, int depth, bool distant)
    {
        if (depth > 12 || !_portal.contains(id)) return;
        try
        {
            switch (id.id >> 24)
            {
                case 0x47:
                    using (var reader = _portal.getFileReader(id))
                    {
                        // Only the model reference is needed. The rest of an entity may contain server-only properties.
                        var flags = reader.ReadEnum<EntityDesc.PackFlag>();
                        if (flags.HasFlag(EntityDesc.PackFlag.DATABASE)) reader.ReadDataId();
                        if (flags.HasFlag(EntityDesc.PackFlag.TYPE)) reader.ReadEnum<EntityType>();
                        if (flags.HasFlag(EntityDesc.PackFlag.RUNTIMEID)) reader.ReadInstanceId();
                        if (flags.HasFlag(EntityDesc.PackFlag.DATAID))
                            ReadParts(reader.ReadDataId(), frame, result, depth + 1, distant);
                    }
                    break;
                case 0x1F:
                    using (var reader = _portal.getFileReader(id))
                    {
                        var visual = new VisualDesc(reader);
                        if (visual.packFlags.HasFlag(VisualDesc.PackFlag.SCALE))
                            frame = Matrix4x4.CreateScale(visual.scale) * frame;
                        var roots = visual.pgdDescTable?.Values.Where(p => p.setupDid != DataId.NULL && p.parentKey == 0).ToArray() ?? [];
                        if (roots.Length == 0) ReadParts(visual.parentDid, frame, result, depth + 1, distant);
                        foreach (var root in roots) ReadParts(root.setupDid, frame, result, depth + 1, distant);
                    }
                    break;
                case 0x04:
                    using (var reader = _portal.getFileReader(id))
                    {
                        var setup = new CSetup(reader);
                        var pose = setup.placementFrames.GetValueOrDefault(0u) ?? setup.placementFrames.Values.FirstOrDefault();
                        var frames = new Matrix4x4[Math.Max(setup.meshes.Count, setup.bones.Count)];
                        for (var i = 0; i < frames.Length; i++)
                        {
                            var local = Matrix4x4.Identity;
                            if (pose is not null && i < pose.keyframes.Count)
                            {
                                var key = pose.keyframes[i];
                                local = Matrix4x4.CreateScale(key.scale) * Matrix4x4.CreateFromQuaternion(key.rot)
                                    * Matrix4x4.CreateTranslation(key.offset);
                            }
                            if (i < setup.bones.Count && setup.bones[i].parentIndex < i)
                                local *= frames[setup.bones[i].parentIndex];
                            frames[i] = local;
                            if (i < setup.meshes.Count) ReadParts(setup.meshes[i], local * frame, result, depth + 1, distant);
                        }
                    }
                    break;
                case 0x06:
                    var transform = WpfTransform(frame);
                    foreach (var (mesh, material) in Meshes(id, distant)) result.Add(new Part(mesh, material, transform));
                    break;
            }
        }
        catch (Exception ex) when (CanSkip(ex)) { }
    }

    private (MeshGeometry3D, Material)[] Meshes(DataId id, bool distant)
    {
        var key = (id, distant);
        if (_meshes.TryGetValue(key, out var known)) return known;
        using var reader = _portal.getFileReader(id);
        if (reader.ReadDataId() != id) return _meshes[key] = [];
        var native = new CStaticMesh(reader);
        var (format, bytes) = (native.vertexArray.vertexFormat, native.vertexArray.vertexData);
        var stride = (int)format.vertexSize;
        if (!format.hasOrigin || stride < 12 || bytes.Length % stride != 0 || native.geometry.degrades.Count == 0)
            return _meshes[key] = [];

        var positions = new Point3DCollection(bytes.Length / stride);
        var normals = new Vector3DCollection(bytes.Length / stride);
        var uv = new PointCollection(bytes.Length / stride);
        var hasNormal = format.offsetNormal != 0;
        var hasUv = format.numTexCoordPairs > 0;
        for (var vertex = 0; vertex < bytes.Length; vertex += stride)
        {
            var at = vertex + (int)format.offsetOrigin;
            positions.Add(new Point3D(BitConverter.ToSingle(bytes, at), BitConverter.ToSingle(bytes, at + 4), BitConverter.ToSingle(bytes, at + 8)));
            if (hasNormal)
            {
                at = vertex + (int)format.offsetNormal;
                normals.Add(new Vector3D(BitConverter.ToSingle(bytes, at), BitConverter.ToSingle(bytes, at + 4), BitConverter.ToSingle(bytes, at + 8)));
            }
            if (hasUv)
            {
                at = vertex + (int)format.offsetTexCoordPairs[0];
                uv.Add(new Point(BitConverter.ToSingle(bytes, at), BitConverter.ToSingle(bytes, at + 4)));
            }
        }
        if (positions.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
            return _meshes[key] = [];
        positions.Freeze(); normals.Freeze(); uv.Freeze();

        var result = new List<(MeshGeometry3D, Material)>();
        var detail = distant ? native.geometry.degrades.LastOrDefault(level => level.materials.Count > 0) : native.geometry.degrades[0];
        foreach (var fragment in detail?.materials ?? [])
        {
            if (fragment.indices.Count < 3 || fragment.indices.Count % 3 != 0 || fragment.indices.Any(i => i >= positions.Count)) continue;
            var mesh = new MeshGeometry3D
            {
                Positions = positions, Normals = normals, TextureCoordinates = uv,
                TriangleIndices = new Int32Collection(fragment.indices.Select(i => (int)i))
            };
            mesh.Freeze();
            var material = hasUv && fragment.materialIndex < native.materialInstanceDids.Count
                ? MaterialFor(native.materialInstanceDids[(int)fragment.materialIndex]) : DefaultMaterial;
            result.Add((mesh, material));
        }
        return _meshes[key] = result.ToArray();
    }

    private Material MaterialFor(DataId id)
    {
        if (_materials.TryGetValue(id, out var known)) return known;
        var material = DefaultMaterial;
        if (!_portal.contains(id)) return _materials[id] = material;
        try
        {
            using var reader = _portal.getFileReader(id);
            var native = new MaterialInstance(reader);
            var properties = Modifiers(native);
            var textureId = DiffuseTexture(properties)?.valTextureDid ?? MaterialTexture(native.materialDid);
            if (Texture(textureId) is { } texture)
            {
                var brush = new ImageBrush(texture)
                {
                    TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
                    Viewport = new Rect(0, 0, 1, 1), Stretch = Stretch.Fill
                };
                material = new DiffuseMaterial(brush);
                material.Freeze();
            }
            else if (properties.LastOrDefault(p => p.nameId == MaterialPropId.DiffuseColor && p.dataType == RMDataType.COLOR) is { } color)
            {
                var c = color.valColor;
                material = Paint(Color.FromScRgb(1, c.r, c.g, c.b));
            }
        }
        catch (Exception ex) when (CanSkip(ex)) { }
        return _materials[id] = material;
    }

    private List<MaterialProperty> Modifiers(MaterialInstance material)
    {
        var properties = new List<MaterialProperty>();
        foreach (var modifier in material.modifierDids.Where(_portal.contains))
        {
            using var input = _portal.getFileReader(modifier);
            properties.AddRange(new MaterialModifier(input).properties);
        }
        return properties;
    }

    private static MaterialProperty? DiffuseTexture(IEnumerable<MaterialProperty> properties) =>
        properties.Where(p => p.nameId is >= MaterialPropId.DiffuseMap and <= MaterialPropId.DiffuseMap8 &&
            p.dataType == RMDataType.TEXTURE && p.valTextureDid != DataId.NULL).OrderBy(p => p.nameId).FirstOrDefault();

    internal BitmapSource? Texture(DataId id)
    {
        if (_textures.TryGetValue(id, out var known)) return known;
        if (!_portal.contains(id)) return _textures[id] = null;
        using var reader = _portal.getFileReader(id);
        foreach (var level in new RenderTexture(reader).levelSurfaceDids.Where(_portal.contains))
        {
            using var input = _portal.getFileReader(level);
            var surface = new RenderSurface(input);
            if (surface.width > 512 || surface.height > 512 || DecodePixels(surface) is not { } pixels) continue;
            var bitmap = BitmapSource.Create((int)surface.width, (int)surface.height, 96, 96, PixelFormats.Bgra32, null, pixels, (int)surface.width * 4);
            bitmap.Freeze();
            return _textures[id] = bitmap;
        }
        return _textures[id] = null;
    }

    private static byte[]? DecodePixels(RenderSurface surface)
    {
        var pixels = TexturePixels.Decode(surface, surface.sourceData);
        if (pixels is not null || surface.pixelFormat != AC2RE.Definitions.PixelFormat.CUSTOM_R8G8B8A8 ||
            surface.sourceData.Length != surface.width * surface.height * 4) return pixels;
        pixels = (byte[])surface.sourceData.Clone();
        for (var i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        return pixels;
    }

    private static Material Paint(Color color)
    {
        var material = new DiffuseMaterial(new SolidColorBrush(color));
        material.Freeze();
        return material;
    }

    internal static bool CanSkip(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or
        InvalidDataException or IndexOutOfRangeException or KeyNotFoundException or OverflowException;
}
