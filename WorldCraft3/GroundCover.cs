using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace WorldCraft3;

/// <summary>Stable 3D tufts on native grass and forest-floor materials within the editing area.</summary>
internal static class GroundCover
{
    private static readonly Material[] Greens = [Tint(49, 70, 30), Tint(69, 91, 38), Tint(92, 106, 51), Tint(110, 112, 60)];

    public static Model3DGroup Build(Terrain ground, TerrainAppearance appearance, ushort key, double originX, double originY, out int tufts)
    {
        var meshes = Greens.Select(_ => new MeshGeometry3D()).ToArray();
        var random = new Random(key * 1664525 + 1013904223);
        var wx = (key >> 8) * Terrain.Block;
        var wy = (key & 255) * Terrain.Block;
        tufts = 0;
        const double spacing = 3.6;
        for (var x = 0.0; x < Terrain.Block - spacing; x += spacing)
            for (var y = 0.0; y < Terrain.Block - spacing; y += spacing)
            {
                var px = x + random.NextDouble() * spacing;
                var py = y + random.NextDouble() * spacing;
                var column = Math.Clamp((int)Math.Round(px / ground.Spacing), 0, ground.Cells);
                var row = Math.Clamp((int)Math.Round(py / ground.Spacing), 0, ground.Cells);
                if (random.NextDouble() < .22 || !ground.GrassAt(key, column, row, appearance) ||
                    ground.SurfaceHeight(wx + px, wy + py) is not { } z) continue;
                var lx = wx + px - originX;
                var ly = wy + py - originY;
                var mesh = meshes[random.Next(meshes.Length)];
                var height = .28 + random.NextDouble() * .56;
                var heading = random.NextDouble() * Math.Tau;
                for (var blade = 0; blade < 3; blade++)
                {
                    var angle = heading + blade * Math.Tau / 3;
                    var dx = Math.Cos(angle);
                    var dy = Math.Sin(angle);
                    var width = .06 + random.NextDouble() * .05;
                    var tip = height * (.64 + random.NextDouble() * .4);
                    var at = mesh.Positions.Count;
                    mesh.Positions.Add(new Point3D(lx - dy * width, ly + dx * width, z - .02));
                    mesh.Positions.Add(new Point3D(lx + dy * width, ly - dx * width, z - .02));
                    mesh.Positions.Add(new Point3D(lx + dx * tip * .52, ly + dy * tip * .52, z + tip));
                    mesh.TriangleIndices.Add(at);
                    mesh.TriangleIndices.Add(at + 1);
                    mesh.TriangleIndices.Add(at + 2);
                }
                tufts++;
            }

        var cover = new Model3DGroup();
        for (var i = 0; i < meshes.Length; i++)
            if (meshes[i].Positions.Count > 0)
                cover.Children.Add(new GeometryModel3D(meshes[i], Greens[i]) { BackMaterial = Greens[i] });
        cover.Freeze();
        return cover;
    }

    private static Material Tint(byte r, byte g, byte b)
    {
        var result = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(r, g, b)));
        result.Freeze();
        return result;
    }
}
