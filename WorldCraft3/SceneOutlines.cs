using System.Windows.Media;
using System.Windows.Media.Media3D;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// The "Show" outlines (3.3.0): every placement in view of a chosen category (objects, assets, portals, NPCs, enemies, items) gets a box in its
/// category's colour round it and a pin above it, so it stands out from the land and the scenery and is easy to click. The box and the pin
/// are part of the placement for clicking: a click on either selects it, as a click on the placement does. They are sized for the camera's
/// distance, so they stay a few pixels thick when zoomed in or out.
/// </summary>
internal sealed partial class SceneView
{
    /// <summary>The categories the Show strip offers, in its order: the placement kind each covers, the name shown, the colour, what it holds.</summary>
    internal static readonly (string Kind, string Label, Color Colour, string Holds)[] OutlineKinds =
    [
        ("Prop", "Objects", Color.FromRgb(236, 236, 242), "the props, chests and signs placed in the world"),
        ("Lifestone", "Assets", Color.FromRgb(60, 230, 220), "the lifestones and the world's other fixed pieces"),
        ("Portal", "Portals", Color.FromRgb(196, 118, 255), "the portals"),
        ("NPC", "NPCs", Color.FromRgb(84, 152, 255), "the people: vendors, quest givers, trainers"),
        ("Enemy", "Enemies", Color.FromRgb(246, 72, 72), "the creatures that fight"),
        ("Item", "Items", Color.FromRgb(112, 236, 124), "the items lying on the ground"),
    ];

    /// <summary>The Show category a placement falls in (a kind no category names counts with the assets).</summary>
    internal static string OutlineKind(CraftActor actor) => actor.Kind is "Prop" or "Portal" or "NPC" or "Enemy" or "Item" ? actor.Kind : "Lifestone";

    /// <summary>The categories drawn with outlines (their kinds, as <see cref="OutlineKinds"/> names them).</summary>
    public HashSet<string> Outlined { get; } = new(StringComparer.Ordinal);

    /// <summary>After the placements in view were drawn again: the Show strip counts them.</summary>
    public event Action? MarkersRebuilt;

    private readonly Model3DGroup _outlines = new();
    private readonly Dictionary<string, string> _markerKinds = new();
    // Each category's outlines are one mesh; each placement's part of it starts at a vertex (for clicks).
    private readonly Dictionary<GeometryModel3D, List<(int Vertex, string Id)>> _outlineIds = new();
    private double _outlinedAt = double.NaN;

    /// <summary>How many placements of each category are drawn in view now.</summary>
    public Dictionary<string, int> CountInView() =>
        _markerKinds.Values.GroupBy(kind => kind).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The placements drawn in view now, of the given categories (all of them when none is given).</summary>
    public List<string> InView(IReadOnlyCollection<string>? kinds = null) =>
        _markerKinds.Where(m => kinds is null || kinds.Count == 0 || kinds.Contains(m.Value)).Select(m => m.Key).ToList();

    /// <summary>The number of placements outlined now.</summary>
    public int OutlinedCount => _outlineIds.Values.Sum(spans => spans.Count);

    /// <summary>Draws the outlines of the chosen categories round the placements in view.</summary>
    public void DrawOutlines()
    {
        _outlines.Children.Clear(); _outlineIds.Clear();
        _outlinedAt = Distance;
        if (Outlined.Count == 0 || _markers.Count == 0) return;
        var edge = Math.Clamp(Distance * 0.0022, 0.05, 1.5);        // a line a few pixels wide at any zoom
        var pin = Math.Clamp(Distance * 0.05, 1.5, 40);             // the pin's height above the box
        var head = Math.Clamp(Distance * 0.011, 0.35, 9);           // the pin's head, the easiest part to click
        var eye = Eye();
        foreach (var (kind, _, colour, _) in OutlineKinds)
        {
            if (!Outlined.Contains(kind)) continue;
            var mesh = new MeshGeometry3D();
            var spans = new List<(int Vertex, string Id)>();
            foreach (var (id, model) in _markers)
            {
                if (_markerKinds.GetValueOrDefault(id) != kind) continue;
                var bounds = model.Bounds;
                if (bounds.IsEmpty || double.IsNaN(bounds.X) || double.IsInfinity(bounds.SizeX)) continue;
                spans.Add((mesh.Positions.Count, id));
                // Sized for its own distance from the camera: one far off is as easy to see as one near the focus.
                var centre = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
                var scale = eye is { } at ? Math.Clamp((centre - at).Length / Math.Max(1, Distance), 0.4, 6) : 1;
                Outline(mesh, bounds, edge * scale, pin * scale, head * scale);
            }
            if (spans.Count == 0) continue;
            mesh.Freeze();
            var paint = Solid(colour);
            var geometry = new GeometryModel3D(mesh, paint) { BackMaterial = paint };
            _outlines.Children.Add(geometry);
            _outlineIds[geometry] = spans;
        }
    }

    /// <summary>
    /// The category's colour, flat and opaque: a black base lit by nothing, with the colour glowing on it. A glow alone is added to what is
    /// behind it (and a box's far side to its near side), which turns every colour nearly white on the land.
    /// </summary>
    private static Material Solid(Color colour)
    {
        var paint = new MaterialGroup();
        paint.Children.Add(new DiffuseMaterial(Brushes.Black));
        paint.Children.Add(new EmissiveMaterial(new SolidColorBrush(colour)));
        paint.Freeze();
        return paint;
    }

    /// <summary>Where the perspective camera is (scene metres), as <see cref="UpdateCamera"/> puts it; null in the top view, which has no depth.</summary>
    private Point3D? Eye()
    {
        if (TopView || double.IsNaN(_originX)) return null;
        var dir = new Vector3D(Math.Sin(Yaw) * Math.Cos(Pitch), Math.Cos(Yaw) * Math.Cos(Pitch), -Math.Sin(Pitch));
        return Local(FocusX, FocusY, FocusZ) - dir * Distance;
    }

    /// <summary>The outlines stay out of the way while placements are dragged, and come back when they are let go.</summary>
    private void HideOutlines() { _outlines.Children.Clear(); _outlineIds.Clear(); }

    /// <summary>Sizes the outlines again when the camera has come much nearer or gone much further.</summary>
    private void ResizeOutlines()
    {
        if (Outlined.Count == 0 || _dragging || double.IsNaN(_outlinedAt)) return;
        var ratio = Distance / Math.Max(0.01, _outlinedAt);
        if (ratio is < 0.75 or > 1.33) DrawOutlines();
    }

    /// <summary>The placement whose outline a click hit, if it hit one.</summary>
    private string? OutlineAt(GeometryModel3D model, int vertex)
    {
        if (!_outlineIds.TryGetValue(model, out var spans)) return null;
        string? id = null;
        foreach (var span in spans) { if (span.Vertex > vertex) break; id = span.Id; }
        return id;
    }

    /// <summary>A box of edges round the bounds (a little larger, never smaller than a metre a side) and a pin standing on its top.</summary>
    private static void Outline(MeshGeometry3D mesh, Rect3D bounds, double edge, double pin, double head)
    {
        var pad = Math.Max(0.15, edge * 2);
        double cx = bounds.X + bounds.SizeX / 2, cy = bounds.Y + bounds.SizeY / 2;
        double hx = Math.Max(0.5, bounds.SizeX / 2 + pad), hy = Math.Max(0.5, bounds.SizeY / 2 + pad);
        double x0 = cx - hx, x1 = cx + hx, y0 = cy - hy, y1 = cy + hy;
        double z0 = bounds.Z - Math.Min(pad, 0.1), z1 = Math.Max(bounds.Z + bounds.SizeZ + pad, z0 + 1);
        var e = edge / 2;
        foreach (var y in new[] { y0, y1 })
            foreach (var z in new[] { z0, z1 }) Box(mesh, x0 - e, y - e, z - e, x1 + e, y + e, z + e);  // along east
        foreach (var x in new[] { x0, x1 })
            foreach (var z in new[] { z0, z1 }) Box(mesh, x - e, y0 - e, z - e, x + e, y1 + e, z + e);  // along north
        foreach (var x in new[] { x0, x1 })
            foreach (var y in new[] { y0, y1 }) Box(mesh, x - e, y - e, z0 - e, x + e, y + e, z1 + e);  // upright
        // The pin: a stem from the box's top and a diamond on it.
        var top = z1 + pin;
        Box(mesh, cx - e, cy - e, z1, cx + e, cy + e, top - head);
        Diamond(mesh, cx, cy, top, head);
    }

    private static void Box(MeshGeometry3D mesh, double x0, double y0, double z0, double x1, double y1, double z1)
    {
        var b = mesh.Positions.Count;
        mesh.Positions.Add(new Point3D(x0, y0, z0)); mesh.Positions.Add(new Point3D(x1, y0, z0));
        mesh.Positions.Add(new Point3D(x1, y1, z0)); mesh.Positions.Add(new Point3D(x0, y1, z0));
        mesh.Positions.Add(new Point3D(x0, y0, z1)); mesh.Positions.Add(new Point3D(x1, y0, z1));
        mesh.Positions.Add(new Point3D(x1, y1, z1)); mesh.Positions.Add(new Point3D(x0, y1, z1));
        foreach (var f in BoxFaces) mesh.TriangleIndices.Add(b + f);
    }

    private static readonly int[] BoxFaces = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];

    /// <summary>An upright diamond (two pyramids) whose lower point is <paramref name="r"/> under its centre.</summary>
    private static void Diamond(MeshGeometry3D mesh, double x, double y, double z, double r)
    {
        var b = mesh.Positions.Count;
        mesh.Positions.Add(new Point3D(x, y, z + r)); mesh.Positions.Add(new Point3D(x, y, z - r));
        mesh.Positions.Add(new Point3D(x + r * 0.7, y, z)); mesh.Positions.Add(new Point3D(x, y + r * 0.7, z));
        mesh.Positions.Add(new Point3D(x - r * 0.7, y, z)); mesh.Positions.Add(new Point3D(x, y - r * 0.7, z));
        for (var i = 0; i < 4; i++)
        {
            int a = 2 + i, c = 2 + (i + 1) % 4;
            foreach (var f in new[] { 0, a, c, 1, c, a }) mesh.TriangleIndices.Add(b + f);
        }
    }
}
