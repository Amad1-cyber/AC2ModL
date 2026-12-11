using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>The base terrain materials installed in the selected game's surface description.</summary>
internal sealed class TerrainAppearance
{
    internal sealed record Tile(byte[] Pixels, int Width, int Height, double Metres, uint Texture)
    {
        public uint Sample(double x, double y)
        {
            var u = x / Metres;
            var v = -y / Metres;
            var column = (int)((u - Math.Floor(u)) * Width);
            var row = (int)((v - Math.Floor(v)) * Height);
            return BitConverter.ToUInt32(Pixels, (row * Width + column) * 4);
        }
    }

    private sealed record Layer(float MinPitch, float MaxPitch, Tile Tile);
    private readonly Dictionary<byte, Layer[]> _land = new();
    private readonly Tile? _water;
    public IEnumerable<(byte Type, uint Texture, ImageSource Picture)> Materials => _land.OrderBy(pair => pair.Key).Select(pair =>
    {
        var tile = pair.Value[0].Tile;
        var picture = BitmapSource.Create(tile.Width, tile.Height, 96, 96, PixelFormats.Bgra32, null, tile.Pixels, tile.Width * 4);
        picture.Freeze();
        return (pair.Key, tile.Texture, (ImageSource)picture);
    });
    private static readonly HashSet<uint> GrassTextures =
        [0x40000241, 0x40000714, 0x40000259, 0x4000068C, 0x40000258, 0x40000252, 0x4000024E,
         0x40000247, 0x4000068A, 0x40000253, 0x40000248, 0x40000715, 0x40000BF5];

    public TerrainAppearance(NativeModels assets)
    {
        using var reader = assets.OpenRecord(new DataId(0x13000000));
        if (reader is null) return;
        try
        {
            var desc = new CSurfaceDesc(reader);
            if (desc.did.id != 0x13000000 || reader.BaseStream.Position != reader.BaseStream.Length) return;
            foreach (var surface in desc.surfaces)
            {
                var layers = new List<Layer>();
                foreach (var group in surface.terrainMaterials)
                    foreach (var material in group.baseMaterials)
                    {
                        if (Read(assets, material.materialDid, material.tileWidth) is not { } tile) continue;
                        layers.Add(new Layer(group.minPitch, group.maxPitch, tile));
                        break;
                    }
                if (layers.Count != 0) _land[(byte)(surface.surfIndex & 0x7F)] = layers.ToArray();
            }
            _water = Read(assets, desc.farWaterMaterialDid, 28);
        }
        catch (Exception ex) when (NativeModels.CanSkip(ex)) { }
    }

    public Tile? Find(byte type, double pitch, bool water)
    {
        if (water) return _water;
        if (!_land.TryGetValue(type, out var layers)) return null;
        foreach (var layer in layers)
            if (pitch >= layer.MinPitch && pitch <= layer.MaxPitch) return layer.Tile;
        return layers[^1].Tile;
    }

    public bool GrowsGrass(byte type, double pitch) =>
        pitch <= .52 && Find(type, pitch, water: false) is { } tile && GrassTextures.Contains(tile.Texture);

    public byte? SuggestMaterial(LandRockZone zone)
    {
        uint[] preferred = zone switch
        {
            LandRockZone.Cliff or LandRockZone.CapRock => [0x4000042c, 0x4000034a, 0x4000025a, 0x40000250, 0x40000245, 0x4000068d],
            LandRockZone.RockSlope => [0x40000349, 0x4000042b, 0x40000243, 0x40000244, 0x40000523],
            LandRockZone.GlacialIce => [0x40000251, 0x40000245],
            LandRockZone.Sand => [0x40000252, 0x40000258, 0x4000024e, 0x40000246],
            LandRockZone.Shoulder => [0x40000259, 0x4000068c, 0x40000241, 0x40000714],
            _ => [0x40000241, 0x40000714, 0x40000247],
        };
        foreach (var tex in preferred)
            foreach (var (type, layers) in _land)
                if (layers.Any(l => l.Tile.Texture == tex)) return type;
        return null;
    }

    private static Tile? Read(NativeModels assets, DataId material, double width)
    {
        try
        {
            var id = assets.MaterialTexture(material);
            if (assets.Texture(id) is not { } bitmap) return null;
            var bgra = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(bytes, bgra.PixelWidth * 4, 0);
            return new Tile(bytes, bgra.PixelWidth, bgra.PixelHeight, double.IsFinite(width) && width >= 1 ? width : 20, id.id);
        }
        catch (Exception ex) when (NativeModels.CanSkip(ex)) { return null; }
    }
}
