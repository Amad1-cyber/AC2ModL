using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Numerics;
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal enum Tool { Select, Move, Rotate, Scale, Place, Start, PortalDestination }

/// <summary>
/// World Craft's 3D view streams terrain, archived scenery and editable placement models. Right-drag
/// orbits, middle-drag (or Shift+right-drag) pans, the wheel zooms, WASD/QE fly, T switches to a top-down orthographic view.
/// Left-click selects (Ctrl adds); the Move tool drags the selection over the ground (X or Y held: along that axis; Z held: up and
/// down), Rotate turns it, Scale sizes it; Snap rounds to the grid. Every change is reported for the window to validate and commit.
/// </summary>
internal sealed partial class SceneView : Border
{
    private const double Block = Terrain.Block;
    private readonly Viewport3D _viewport = new() { ClipToBounds = true };
    private readonly PerspectiveCamera _perspective = new() { FieldOfView = 55, NearPlaneDistance = 0.5, FarPlaneDistance = 8000, UpDirection = new Vector3D(0, 0, 1) };
    private readonly OrthographicCamera _ortho = new() { NearPlaneDistance = 1, FarPlaneDistance = 20000, UpDirection = new Vector3D(0, 1, 0) };
    private readonly Model3DGroup _land = new(), _objects = new(), _overlay = new(), _layers = new();
    private readonly Model3DGroup _regions = new(), _scenery = new(), _groundCover = new(), _starts = new();
    private sealed record ViewBlock(GeometryModel3D Land, Model3DGroup Scenery, Model3DGroup? Cover, bool Near, bool Textured, int SceneryCount, int Tufts);
    private readonly Dictionary<ushort, ViewBlock> _blocks = new();
    private readonly Dictionary<GeometryModel3D, string> _markerIds = new();
    private readonly Dictionary<string, Model3D> _markers = new();
    private readonly HashSet<GeometryModel3D> _landModels = new();
    private Terrain? _terrain;
    private double _originX = double.NaN, _originY;
    private ushort? _shownCentre;
    private int _shownRadius;
    private Point _last;
    private bool _orbiting, _panning, _dragging;
    private (double X, double Y)? _dragStart;
    private List<(CraftActor Before, CraftActor Now)> _drag = new();
    private readonly HashSet<Key> _held = new();

    public double FocusX = 117 * Block + 135, FocusY = 185 * Block + 15, FocusZ = 126, Yaw, Pitch = 0.6, Distance = 140;
    public bool TopView { get; private set; }
    public double Speed { get; set; } = 1;
    public int Radius { get; set; } = 3;
    public bool Snap { get; set; }
    public double Grid { get; set; } = 1;
    public bool ShowIndoor { get; set; }
    public bool ShowModels { get; set; } = true;
    public bool ShowGrass { get; set; } = true;
    public NativeModels? Models { get; set; }
    public CraftExtent? Extent { get; set; }
    internal int TexturedLandblocks => _blocks.Values.Count(block => block.Textured);
    internal int RenderedScenery => _blocks.Values.Sum(block => block.SceneryCount);
    internal int GrassTufts => ShowGrass ? _blocks.Values.Sum(block => block.Tufts) : 0;
    internal int RenderedModels => _markers.Values.OfType<Model3DGroup>().Count();
    internal int TexturedParts => _markerIds.Keys.Count(model => model.Material is DiffuseMaterial { Brush: ImageBrush } ||
        model.Material is MaterialGroup group && group.Children.Any(part => part is DiffuseMaterial { Brush: ImageBrush }));
    /// <summary>Landblock edges drawn on the land (160 m apart), with each block's id.</summary>
    public bool ShowGrid { get; set; }
    /// <summary>Each landblock tinted by how much it holds (creatures weigh most): where a world is crowded and its server works hardest.</summary>
    public bool ShowDensity { get; set; }
    public Tool Tool { get; set; } = Tool.Select;
    public HashSet<string> Selection { get; } = new();
    public Func<ushort, IEnumerable<CraftActor>> ActorsIn { get; set; } = _ => [];
    public Func<uint, uint> ItemModel { get; set; } = _ => 0;
    public Func<IEnumerable<CraftRegion>> Regions { get; set; } = () => [];
    public Func<string, CraftActor?> Find { get; set; } = _ => null;
    public Func<string, bool> IsHidden { get; set; } = _ => false;
    public Func<string, bool> IsLocked { get; set; } = _ => false;
    /// <summary>The species starts to mark (world metres); All is the "P" start every race shares.</summary>
    public Func<IEnumerable<(double X, double Y, double Z, byte Heading, bool All)>> Starts { get; set; } = () => [];
    public (double X, double Y, double Z)? LastGround { get; private set; }

    public event Action? SelectionChanged;
    public event Action<IReadOnlyList<CraftActor>>? Moved;
    public event Action<double, double, double>? GroundClicked;
    public event Action<string>? Status;
    public event Action? CameraChanged;

    public SceneView()
    {
        Background = new SolidColorBrush(Color.FromRgb(120, 150, 190)); Focusable = true; Child = _viewport; ClipToBounds = true;
        var sky = new LinearGradientBrush(Color.FromRgb(70, 104, 160), Color.FromRgb(170, 190, 215), 90); sky.Freeze(); Background = sky;
        _viewport.Camera = _perspective;
        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Color.FromRgb(110, 110, 120)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(200, 196, 186), new Vector3D(0.6, -0.5, -0.8)));
        _viewport.Children.Add(new ModelVisual3D { Content = lights });
        _viewport.Children.Add(new ModelVisual3D { Content = _land });
        _viewport.Children.Add(new ModelVisual3D { Content = _scenery });
        _viewport.Children.Add(new ModelVisual3D { Content = _groundCover });
        _viewport.Children.Add(new ModelVisual3D { Content = _objects });
        _viewport.Children.Add(new ModelVisual3D { Content = _outlines }); // the Show strip's outlines (SceneOutlines.cs)
        _viewport.Children.Add(new ModelVisual3D { Content = _overlay });
        _viewport.Children.Add(new ModelVisual3D { Content = _layers });
        _viewport.Children.Add(new ModelVisual3D { Content = _regions });
        _viewport.Children.Add(new ModelVisual3D { Content = _starts });
        MouseDown += OnMouseDown; MouseMove += OnMouseMove; MouseUp += OnMouseUp; MouseWheel += OnWheel;
        KeyDown += OnKeyDown; KeyUp += (_, e) => _held.Remove(e.Key);
        LostMouseCapture += (_, _) => { _orbiting = _panning = false; if (_dragging) EndDrag(); };
    }

    public Terrain? Land
    {
        get => _terrain;
        set { _terrain = value; ReloadLandscape(); }
    }

    // ---- world <-> scene ------------------------------------------------------------------------------------------------------

    public static (double X, double Y) WorldOf(CraftActor a)
    {
        var cell = a.Point.CellId;
        return ((cell >> 24) * Block + a.X, ((cell >> 16) & 255) * Block + a.Y);
    }

    public static bool Outdoor(CraftActor a) => (a.Point.CellId & 0xFFFF) is > 0 and <= 64;

    /// <summary>The outdoor cell holding a world position (8 x 8 cells of 20 m a landblock, as OutdoorGrid.CellAt).</summary>
    public static (string Cell, float X, float Y) CellAt(double worldX, double worldY)
    {
        var bx = Math.Clamp((int)Math.Floor(worldX / Block), 0, 255); var by = Math.Clamp((int)Math.Floor(worldY / Block), 0, 255);
        var x = (float)Math.Clamp(worldX - bx * Block, 0, 159.99); var y = (float)Math.Clamp(worldY - by * Block, 0, 159.99);
        var cell = ((uint)bx << 24) | ((uint)by << 16) | (uint)(Math.Clamp((int)(x / 20), 0, 7) * 8 + Math.Clamp((int)(y / 20), 0, 7) + 1);
        return ($"{cell:X8}", x, y);
    }

    private Point3D Local(double wx, double wy, double wz) => new(wx - _originX, wy - _originY, wz);

    public double GroundAt(double wx, double wy, double fallback) => _terrain?.Ground(wx, wy) ?? fallback;

    public byte? GroundType()
    {
        if (_terrain is null || FocusX < 0 || FocusY < 0 || FocusX >= 256 * Block || FocusY >= 256 * Block) return null;
        var key = (ushort)(((int)(FocusX / Block) << 8) | (int)(FocusY / Block));
        if (!_terrain.Has(key)) return null;
        return _terrain.Type(key, Math.Clamp((int)Math.Round(FocusX % Block / _terrain.Spacing), 0, _terrain.Cells),
            Math.Clamp((int)Math.Round(FocusY % Block / _terrain.Spacing), 0, _terrain.Cells));
    }

    public void ReloadLandscape() { ClearLandscape(); Refresh(); }

    private void ClearLandscape()
    {
        _blocks.Clear();
        _land.Children.Clear();
        _scenery.Children.Clear();
        _groundCover.Children.Clear();
        _landModels.Clear();
        _shownCentre = null;
    }

    public void DrawGrass()
    {
        _groundCover.Children.Clear();
        if (ShowGrass)
            foreach (var block in _blocks.Values)
                if (block.Cover is not null) _groundCover.Children.Add(block.Cover);
    }

    // ---- camera ---------------------------------------------------------------------------------------------------------------

    public void FocusOn(double wx, double wy, double wz, double? distance = null)
    {
        FocusX = wx; FocusY = wy; FocusZ = wz; if (distance is { } d) Distance = d; Refresh();
    }

    public void FocusOn(CraftActor a)
    {
        var (x, y) = WorldOf(a); FocusOn(x, y, a.Z, Math.Min(Distance, 80));
    }

    public void ToggleTop() { TopView = !TopView; UpdateCamera(); }

    private void UpdateCamera()
    {
        if (double.IsNaN(_originX)) return;
        var focus = Local(FocusX, FocusY, FocusZ);
        if (TopView)
        {
            _ortho.Position = new Point3D(focus.X, focus.Y, focus.Z + 3000); _ortho.LookDirection = new Vector3D(0, 0, -1);
            _ortho.UpDirection = new Vector3D(Math.Sin(Yaw), Math.Cos(Yaw), 0); // the top view turned as the 3D view is
            _ortho.Width = Distance * 2; _viewport.Camera = _ortho; DrawStarts(); ResizeOutlines(); CameraChanged?.Invoke(); return;
        }
        var dir = new Vector3D(Math.Sin(Yaw) * Math.Cos(Pitch), Math.Cos(Yaw) * Math.Cos(Pitch), -Math.Sin(Pitch));
        _perspective.Position = focus - dir * Distance; _perspective.LookDirection = dir * Distance;
        _perspective.FarPlaneDistance = Math.Max(2000, (Radius + 1) * Block * 1.6 + Distance);
        _viewport.Camera = _perspective;
        DrawStarts(); // the P turns to face the camera and keeps its size on screen
        ResizeOutlines();
        CameraChanged?.Invoke();
    }

    /// <summary>Streams the land round the focus, rebuilds the markers in it, and moves the camera.</summary>
    public void Refresh()
    {
        if (Extent is { } extent)
        {
            FocusX = Math.Clamp(FocusX, extent.MinX * Block, (extent.MinX + extent.Width) * Block - .01);
            FocusY = Math.Clamp(FocusY, extent.MinY * Block, (extent.MinY + extent.Height) * Block - .01);
        }
        if (double.IsNaN(_originX) || Math.Abs(FocusX - _originX) > 4000 || Math.Abs(FocusY - _originY) > 4000)
        {
            _originX = Math.Floor(FocusX / Block) * Block; _originY = Math.Floor(FocusY / Block) * Block;
            ClearLandscape();
        }
        var centre = (ushort)((Math.Clamp((int)(FocusX / Block), 0, 255) << 8) | Math.Clamp((int)(FocusY / Block), 0, 255));
        if (_shownCentre != centre || _shownRadius != Radius)
        {
            _shownCentre = centre; _shownRadius = Radius;
            var wanted = Around(centre).ToHashSet();
            foreach (var gone in _blocks.Keys.Where(k => !wanted.Contains(k) || _blocks[k].Near != Near(k, centre)).ToArray())
            {
                var block = _blocks[gone];
                _land.Children.Remove(block.Land);
                _landModels.Remove(block.Land);
                _scenery.Children.Remove(block.Scenery);
                _blocks.Remove(gone);
            }
            if (_terrain is { } land)
                foreach (var key in wanted.Where(k => !_blocks.ContainsKey(k)))
                    AddLandblock(land, key, Near(key, centre));
            DrawGrass();
        }
        RebuildMarkers();
        DrawLayers();
        DrawRegions();
        UpdateCamera();
    }

    private static bool Near(ushort key, ushort centre) =>
        Math.Abs((key >> 8) - (centre >> 8)) <= 1 && Math.Abs((key & 255) - (centre & 255)) <= 1;

    private void AddLandblock(Terrain terrain, ushort key, bool near)
    {
        var assets = Models;
        if (terrain.Build(key, _originX, _originY, assets?.Landscape, near, out var textured) is not { } land) return;
        var scenery = new Model3DGroup();
        var sceneryCount = 0;
        if (assets is not null)
        {
            var shift = Matrix4x4.CreateTranslation((float)((key >> 8) * Block - _originX), (float)((key & 255) * Block - _originY), 0);
            foreach (var item in assets.LandScenery(key))
            {
                var parts = assets.ForModel(item.Asset, distant: !near);
                if (parts.Count == 0) continue;
                var group = new Model3DGroup { Transform = NativeModels.WpfTransform(item.Frame * shift) };
                foreach (var part in parts)
                    group.Children.Add(new GeometryModel3D(part.Mesh, part.Material) { BackMaterial = part.Material, Transform = part.Transform });
                scenery.Children.Add(group);
                sceneryCount++;
            }
        }
        scenery.Freeze();
        var tufts = 0;
        var cover = near && assets is not null ? GroundCover.Build(terrain, assets.Landscape, key, _originX, _originY, out tufts) : null;
        _blocks[key] = new ViewBlock(land, scenery, cover, near, textured, sceneryCount, tufts);
        _land.Children.Add(land);
        _landModels.Add(land);
        _scenery.Children.Add(scenery);
    }

    public void DrawRegions()
    {
        _regions.Children.Clear();
        if (double.IsNaN(_originX)) return;
        foreach (var region in Regions())
        {
            var centre = region.Centre;
            var cell = centre.CellId;
            if (!ShowIndoor && (cell & 0xFFFF) >= 0x100) continue;
            var x = (cell >> 24) * Block + centre.X;
            var y = ((cell >> 16) & 255) * Block + centre.Y;
            var distance = (Radius + 1) * Block;
            if (Math.Abs(x - FocusX) > distance + region.HalfWidth || Math.Abs(y - FocusY) > distance + region.HalfDepth) continue;
            var origin = Local(x, y, centre.Z);
            var mesh = new MeshGeometry3D();
            foreach (var dz in new[] { -region.HalfHeight, region.HalfHeight })
            foreach (var dy in new[] { -region.HalfDepth, region.HalfDepth })
            foreach (var dx in new[] { -region.HalfWidth, region.HalfWidth })
                mesh.Positions.Add(new Point3D(origin.X + dx, origin.Y + dy, origin.Z + dz));
            foreach (var index in new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4,
                                          2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 })
                mesh.TriangleIndices.Add(index);
            var color = region.Kind switch
            {
                CraftRegionKind.Safe => Color.FromArgb(63, 59, 245, 158),
                CraftRegionKind.Conflict => Color.FromArgb(63, 249, 166, 70),
                CraftRegionKind.Kill => Color.FromArgb(74, 250, 65, 77),
                CraftRegionKind.Barrier => Color.FromArgb(72, 143, 202, 255),
                _ => Color.FromArgb(63, 208, 143, 255)
            };
            var material = new EmissiveMaterial(new SolidColorBrush(color));
            _regions.Children.Add(new GeometryModel3D(mesh, material) { BackMaterial = material });
        }
    }

    /// <summary>The grid and density layers over the blocks in view.</summary>
    public void DrawLayers()
    {
        _layers.Children.Clear();
        if (double.IsNaN(_originX) || _shownCentre is not { } centre || _terrain is null || !ShowGrid && !ShowDensity) return;
        var keys = Around(centre).Where(_terrain.Has).ToList();
        if (ShowDensity)
        {
            var weights = keys.ToDictionary(k => k, k => ActorsIn(k).Where(a => a.Enabled && Outdoor(a)).Sum(a => a.Kind == "Enemy" ? 3 : 1));
            var most = Math.Max(1, weights.Values.DefaultIfEmpty(0).Max());
            foreach (var key in keys)
            {
                var share = weights[key] / (double)most; if (share <= 0) continue;
                var colour = Color.FromArgb((byte)(60 + 110 * share), (byte)(255 * share), (byte)(200 * (1 - share)), 40);
                _layers.Children.Add(Sheet(key, colour, 1.5));
            }
        }
        if (ShowGrid)
            foreach (var key in keys)
            {
                double x0 = (key >> 8) * Block - _originX, y0 = (key & 255) * Block - _originY;
                var mesh = new MeshGeometry3D();
                for (var i = 0; i < _terrain!.Side - 1; i++)
                {
                    // The block's south and west edges, following the ground (the neighbours draw the others).
                    Strip(mesh, x0 + i * _terrain.Spacing, y0, x0 + (i + 1) * _terrain.Spacing, y0, key);
                    Strip(mesh, x0, y0 + i * _terrain.Spacing, x0, y0 + (i + 1) * _terrain.Spacing, key);
                }
                _layers.Children.Add(new GeometryModel3D(mesh, Glow(Color.FromRgb(255, 214, 90))));
            }
    }

    /// <summary>A translucent sheet over a landblock, lifted above the ground by <paramref name="lift"/> metres.</summary>
    private GeometryModel3D Sheet(ushort key, Color colour, double lift)
    {
        double x0 = (key >> 8) * Block - _originX, y0 = (key & 255) * Block - _originY;
        var mesh = new MeshGeometry3D();
        var side = _terrain!.Side;
        var spacing = _terrain.Spacing;
        for (var c = 0; c < side; c++)
            for (var r = 0; r < side; r++)
                mesh.Positions.Add(new Point3D(x0 + c * spacing, y0 + r * spacing, _terrain.Vertex(key, c, r)!.Value + lift));
        for (var c = 0; c < side - 1; c++)
            for (var r = 0; r < side - 1; r++)
            {
                int a = c * side + r, b = (c + 1) * side + r, d = c * side + r + 1, e = (c + 1) * side + r + 1;
                foreach (var i in new[] { a, b, e, a, e, d }) mesh.TriangleIndices.Add(i);
            }
        var brush = new SolidColorBrush(colour); brush.Freeze();
        var material = new EmissiveMaterial(brush);
        return new GeometryModel3D(mesh, material) { BackMaterial = material };
    }

    /// <summary>A thin glowing band on the ground from one point to another (scene metres).</summary>
    private void Strip(MeshGeometry3D mesh, double x0, double y0, double x1, double y1, ushort key)
    {
        double Z(double x, double y) => GroundAt(x + _originX, y + _originY, 0) + 0.3;
        var width = Math.Max(0.25, Distance * 0.004);
        var dx = y1 - y0; var dy = -(x1 - x0); var length = Math.Sqrt(dx * dx + dy * dy); dx = dx / length * width; dy = dy / length * width;
        var b = mesh.Positions.Count;
        mesh.Positions.Add(new Point3D(x0 - dx, y0 - dy, Z(x0, y0))); mesh.Positions.Add(new Point3D(x0 + dx, y0 + dy, Z(x0, y0)));
        mesh.Positions.Add(new Point3D(x1 + dx, y1 + dy, Z(x1, y1))); mesh.Positions.Add(new Point3D(x1 - dx, y1 - dy, Z(x1, y1)));
        foreach (var i in new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 }) mesh.TriangleIndices.Add(b + i);
    }

    private IEnumerable<ushort> Around(ushort centre)
    {
        int cx = centre >> 8, cy = centre & 255;
        for (var x = Math.Max(0, cx - Radius); x <= Math.Min(255, cx + Radius); x++)
            for (var y = Math.Max(0, cy - Radius); y <= Math.Min(255, cy + Radius); y++)
                if (Extent is null || Extent.Contains(x, y)) yield return (ushort)((x << 8) | y);
    }

    // ---- markers --------------------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, (MeshGeometry3D Mesh, Material Material)> Kinds = new()
    {
        ["Prop"] = (Mesh(1.2, 1.2, 1.2), Paint(Color.FromRgb(196, 200, 210))),
        ["NPC"] = (Mesh(0.7, 0.7, 2.0), Paint(Color.FromRgb(60, 110, 245))),
        ["Enemy"] = (Mesh(1.0, 1.4, 1.6), Paint(Color.FromRgb(220, 56, 56))),
        ["Portal"] = (Mesh(3.0, 0.6, 3.5), Paint(Color.FromRgb(160, 80, 230))),
        ["Lifestone"] = (Mesh(0.8, 0.8, 3.0), Paint(Color.FromRgb(60, 220, 220))),
    };
    private static readonly Material Selected = Glow(Color.FromRgb(255, 214, 90));
    private static readonly Material Changed = Glow(Color.FromRgb(60, 60, 20));

    private static Material Paint(Color c) { var m = new DiffuseMaterial(new SolidColorBrush(c)); m.Freeze(); return m; }
    private static Material Glow(Color c) { var m = new EmissiveMaterial(new SolidColorBrush(c)); m.Freeze(); return m; }

    /// <summary>A box standing on its base with a nose on its front (+Y), so its heading shows.</summary>
    private static MeshGeometry3D Mesh(double w, double d, double h)
    {
        var mesh = new MeshGeometry3D();
        void Box(double x0, double y0, double z0, double x1, double y1, double z1)
        {
            var b = mesh.Positions.Count;
            Point3D[] p = [new(x0, y0, z0), new(x1, y0, z0), new(x1, y1, z0), new(x0, y1, z0), new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1)];
            foreach (var q in p) mesh.Positions.Add(q);
            int[] faces = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
            foreach (var f in faces) mesh.TriangleIndices.Add(b + f);
        }
        Box(-w / 2, -d / 2, 0, w / 2, d / 2, h);
        Box(-w / 6, d / 2, h * 0.55, w / 6, d / 2 + Math.Max(0.3, d * 0.35), h * 0.8);
        mesh.Freeze(); return mesh;
    }

    private static Transform3D Place(Point3D at, byte heading, double scale)
    {
        var t = new Transform3DGroup();
        t.Children.Add(new ScaleTransform3D(scale, scale, scale));
        t.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), -heading * 360.0 / 255)));
        t.Children.Add(new TranslateTransform3D(at.X, at.Y, at.Z));
        t.Freeze(); return t;
    }

    public Func<string, bool> IsChanged { get; set; } = _ => false;

    public void RebuildMarkers()
    {
        _objects.Children.Clear(); _markerIds.Clear(); _markers.Clear(); _markerKinds.Clear();
        if (double.IsNaN(_originX) || _shownCentre is not { } centre) { DrawOutlines(); MarkersRebuilt?.Invoke(); return; }
        foreach (var key in Around(centre))
            foreach (var actor in ActorsIn(key))
            {
                if (IsHidden(actor.Id) || !actor.Enabled && !Selection.Contains(actor.Id) || !Outdoor(actor) && !ShowIndoor) continue;
                AddMarker(actor);
            }
        DrawGizmo();
        DrawStarts();
        DrawOutlines();
        if (ShowDensity) DrawLayers();
        MarkersRebuilt?.Invoke();
    }

    /// <summary>
    /// The player start marks: a gold "P" on a pillar over a ring where every race starts (the P start), a thin silver pillar for a single
    /// species' own start; the pillar's nose points the way new characters face.
    /// </summary>
    public void DrawStarts()
    {
        _starts.Children.Clear();
        if (double.IsNaN(_originX)) return;
        var size = Math.Clamp(Distance * 0.02, 1.5, 12);
        foreach (var (wx, wy, wz, heading, all) in Starts())
        {
            var at = Local(wx, wy, wz);
            MeshGeometry3D Mesh() => new();
            void Box(MeshGeometry3D mesh, double x0, double y0, double z0, double x1, double y1, double z1)
            {
                var b = mesh.Positions.Count;
                Point3D[] p = [new(x0, y0, z0), new(x1, y0, z0), new(x1, y1, z0), new(x0, y1, z0), new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1)];
                foreach (var q in p) mesh.Positions.Add(q);
                int[] faces = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
                foreach (var f in faces) mesh.TriangleIndices.Add(b + f);
            }
            var s = all ? size : size * 0.6;
            var t = 0.12 * s;
            var body = Mesh();
            Box(body, -t, -t, 0, t, t, 2.2 * s);                       // the pillar
            Box(body, -t / 2, t, 1.1 * s, t / 2, t + 0.5 * s, 1.3 * s); // its nose: the way new characters face
            var glow = Glow(all ? Color.FromRgb(255, 200, 40) : Color.FromRgb(210, 214, 224));
            if (all)
            {
                // A ring on the ground round the pillar.
                const int segments = 24;
                for (var i = 0; i < segments; i++)
                {
                    double a0 = i * 2 * Math.PI / segments, a1 = (i + 1) * 2 * Math.PI / segments, r0 = 1.4 * s, r1 = 1.7 * s;
                    var n = body.Positions.Count;
                    body.Positions.Add(new Point3D(r0 * Math.Cos(a0), r0 * Math.Sin(a0), 0.15)); body.Positions.Add(new Point3D(r1 * Math.Cos(a0), r1 * Math.Sin(a0), 0.15));
                    body.Positions.Add(new Point3D(r1 * Math.Cos(a1), r1 * Math.Sin(a1), 0.15)); body.Positions.Add(new Point3D(r0 * Math.Cos(a1), r0 * Math.Sin(a1), 0.15));
                    foreach (var f in new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 }) body.TriangleIndices.Add(n + f);
                }
                // The letter P above the pillar (stem, top, the bowl's right side, middle), turned to face the camera whichever way it looks.
                var letter = Mesh();
                double x0 = -0.5 * s, z0 = 2.4 * s, h = 2.0 * s, w = 1.1 * s, b = 0.26 * s;
                Box(letter, x0, -t, z0, x0 + b, t, z0 + h);
                Box(letter, x0, -t, z0 + h - b, x0 + w, t, z0 + h);
                Box(letter, x0 + w - b, -t, z0 + h * 0.45, x0 + w, t, z0 + h);
                Box(letter, x0, -t, z0 + h * 0.45, x0 + w, t, z0 + h * 0.45 + b);
                var facing = new Transform3DGroup();
                facing.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), -Yaw * 180 / Math.PI)));
                facing.Children.Add(new TranslateTransform3D(at.X, at.Y, at.Z));
                facing.Freeze();
                _starts.Children.Add(new GeometryModel3D(letter, glow) { BackMaterial = glow, Transform = facing });
            }
            _starts.Children.Add(new GeometryModel3D(body, glow) { BackMaterial = glow, Transform = Place(at, heading, 1) });
        }
    }

    /// <summary>The ground under the mouse when it is over the 3D view, else null.</summary>
    public (double X, double Y, double Z)? GroundAtMouse() => IsMouseOver ? GroundUnder(Mouse.GetPosition(this)) : null;

    private void AddMarker(CraftActor actor)
    {
        var (wx, wy) = WorldOf(actor);
        var selected = Selection.Contains(actor.Id);
        var emphasis = selected ? Selected : IsChanged(actor.Id) ? Changed : null;
        var transform = Place(Local(wx, wy, actor.Z), actor.Heading, Math.Clamp(actor.Scale, 0.1, 10));
        Model3D model;
        var distant = !selected && (Math.Abs(wx - FocusX) > Block || Math.Abs(wy - FocusY) > Block);
        var parts = ShowModels && Models is { } assets ? actor.Role == CraftPlacementRole.GroundItem
            ? assets.ForModel(new DataId(ItemModel((uint)CraftActor.ParseId(actor.TemplateId))), distant)
            : assets.ForTemplate(actor.TemplateId, distant) : [];
        if (parts.Count > 0)
        {
            var group = new Model3DGroup { Transform = transform };
            foreach (var part in parts)
            {
                var material = Highlight(part.Material, emphasis);
                var geometry = new GeometryModel3D(part.Mesh, material) { BackMaterial = material, Transform = part.Transform };
                group.Children.Add(geometry);
                _markerIds[geometry] = actor.Id;
            }
            model = group;
        }
        else
        {
            var (mesh, paint) = Kinds.GetValueOrDefault(actor.Kind, Kinds["Prop"]);
            var marker = new GeometryModel3D(mesh, Highlight(paint, emphasis)) { Transform = transform };
            _markerIds[marker] = actor.Id;
            model = marker;
        }
        _objects.Children.Add(model);
        _markers[actor.Id] = model;
        _markerKinds[actor.Id] = OutlineKind(actor);
    }

    private static Material Highlight(Material paint, Material? emphasis)
    {
        if (emphasis is null) return paint;
        var group = new MaterialGroup();
        group.Children.Add(paint);
        group.Children.Add(emphasis);
        group.Freeze();
        return group;
    }

    /// <summary>The move gizmo at the first selected placement: east (red), north (green) and up (blue).</summary>
    private void DrawGizmo()
    {
        _overlay.Children.Clear();
        if (Selection.Count == 0 || Find(Selection.First()) is not { } a) return;
        var (wx, wy) = WorldOf(a); var at = Local(wx, wy, a.Z); var length = Math.Max(3, Distance * 0.08); var thin = Math.Max(0.08, Distance * 0.003);
        void Arm(Vector3D axis, Color c)
        {
            var mesh = new MeshGeometry3D();
            var x1 = axis.X > 0 ? length : thin; var y1 = axis.Y > 0 ? length : thin; var z1 = axis.Z > 0 ? length : thin;
            Point3D[] p = [new(-thin, -thin, 0), new(x1, -thin, 0), new(x1, y1, 0), new(-thin, y1, 0), new(-thin, -thin, z1), new(x1, -thin, z1), new(x1, y1, z1), new(-thin, y1, z1)];
            foreach (var q in p) mesh.Positions.Add(new Point3D(q.X + at.X, q.Y + at.Y, q.Z + at.Z + 0.05));
            int[] faces = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
            foreach (var f in faces) mesh.TriangleIndices.Add(f);
            _overlay.Children.Add(new GeometryModel3D(mesh, Glow(c)));
        }
        Arm(new Vector3D(1, 0, 0), Color.FromRgb(230, 60, 60)); Arm(new Vector3D(0, 1, 0), Color.FromRgb(60, 220, 90)); Arm(new Vector3D(0, 0, 1), Color.FromRgb(70, 120, 255));
    }

    // ---- picking --------------------------------------------------------------------------------------------------------------

    private (string? Id, Point3D? Ground) Pick(Point at, bool groundOnly = false)
    {
        string? id = null; Point3D? ground = null;
        VisualTreeHelper.HitTest(_viewport, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult hit || hit.ModelHit is not GeometryModel3D model) return HitTestResultBehavior.Continue;
            if (!groundOnly && _markerIds.TryGetValue(model, out var found)) { id = found; return HitTestResultBehavior.Stop; }
            if (!groundOnly && OutlineAt(model, hit.VertexIndex1) is { } outlined) { id = outlined; return HitTestResultBehavior.Stop; }
            if (_landModels.Contains(model)) { ground = hit.PointHit; return groundOnly || id is null ? HitTestResultBehavior.Stop : HitTestResultBehavior.Continue; }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(at));
        return (id, ground);
    }

    private (double X, double Y, double Z)? GroundUnder(Point at) =>
        Pick(at, groundOnly: true).Ground is { } g ? (g.X + _originX, g.Y + _originY, g.Z) : null;

    // ---- mouse and keys -------------------------------------------------------------------------------------------------------

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus(); _last = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Right && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || e.ChangedButton == MouseButton.Middle) { _panning = true; CaptureMouse(); return; }
        if (e.ChangedButton == MouseButton.Right) { _orbiting = true; CaptureMouse(); return; }
        if (e.ChangedButton != MouseButton.Left) return;
        var (id, ground) = Pick(_last);
        if (ground is { } g) { LastGround = (g.X + _originX, g.Y + _originY, g.Z); }
        if (Tool is Tool.Place or Tool.Start or Tool.PortalDestination)
        {
            if (ground is not null && LastGround is { } p) GroundClicked?.Invoke(p.X, p.Y, p.Z);
            return;
        }
        var add = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (id is not null)
        {
            if (!add && !Selection.Contains(id)) Selection.Clear();
            if (add && Selection.Contains(id)) Selection.Remove(id); else Selection.Add(id);
            SelectionChanged?.Invoke();
            if (Tool is Tool.Move or Tool.Rotate or Tool.Scale && Selection.Contains(id)) BeginDrag();
        }
        else if (!add && Selection.Count > 0) { Selection.Clear(); SelectionChanged?.Invoke(); }
        RebuildMarkers();
        if (LastGround is { } at) Status?.Invoke($"Ground {at.X % Block:0.0}, {at.Y % Block:0.0}, {at.Z:0.0} in landblock {(int)(at.X / Block):X2}{(int)(at.Y / Block):X2}");
    }

    private void BeginDrag()
    {
        var locked = Selection.Where(IsLocked).ToList();
        if (locked.Count > 0) { Status?.Invoke($"{locked.Count} selected placement(s) are locked: unlock them in the outliner to move them."); return; }
        _drag = Selection.Select(Find).OfType<CraftActor>().Select(a => (CraftDocument.Clone(a), CraftDocument.Clone(a))).ToList();
        _dragStart = Tool == Tool.Move ? GroundUnder(_last) is { } g ? (g.X, g.Y) : null : (_last.X, _last.Y);
        if (_dragStart is null || _drag.Count == 0) return;
        _dragging = true; CaptureMouse(); HideOutlines();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var now = e.GetPosition(this); var dx = now.X - _last.X; var dy = now.Y - _last.Y;
        if (_orbiting) { Yaw += dx * 0.008; Pitch = Math.Clamp(Pitch + dy * 0.006, 0.05, 1.5); _last = now; UpdateCamera(); return; }
        if (_panning)
        {
            var scale = Distance / Math.Max(200, ActualHeight) * 1.6;
            FocusX += (-Math.Cos(Yaw) * dx + Math.Sin(Yaw) * dy) * scale;
            FocusY += (Math.Sin(Yaw) * dx + Math.Cos(Yaw) * dy) * scale;
            FocusZ = GroundAt(FocusX, FocusY, FocusZ);
            _last = now; Refresh(); return;
        }
        if (!_dragging || _dragStart is not { } start) return;
        var vertical = Keyboard.IsKeyDown(Key.Z);
        for (var i = 0; i < _drag.Count; i++)
        {
            var (before, moved) = _drag[i];
            var (bx, by) = WorldOf(before);
            switch (Tool)
            {
                case Tool.Move when vertical:
                    moved.Z = (float)(before.Z - (now.Y - start.Y) * Distance / 600);
                    if (Snap) moved.Z = (float)(Math.Round(moved.Z / Grid) * Grid);
                    break;
                case Tool.Move:
                    if (GroundUnder(now) is not { } g) continue;
                    double mx = g.X - start.X, my = g.Y - start.Y;
                    if (Keyboard.IsKeyDown(Key.X)) my = 0; else if (Keyboard.IsKeyDown(Key.Y)) mx = 0;
                    double nx = bx + mx, ny = by + my;
                    if (Snap) { nx = Math.Round(nx / Grid) * Grid; ny = Math.Round(ny / Grid) * Grid; }
                    var lift = before.Z - GroundAt(bx, by, before.Z);
                    (moved.Cell, moved.X, moved.Y) = Outdoor(before) ? CellAt(nx, ny) : (before.Cell, (float)(nx - (before.Point.CellId >> 24) * Block), (float)(ny - ((before.Point.CellId >> 16) & 255) * Block));
                    moved.Z = (float)(Outdoor(before) ? GroundAt(nx, ny, before.Z) + Math.Max(0, lift) : before.Z);
                    break;
                case Tool.Rotate:
                    var turn = (int)Math.Round((now.X - start.X) / 2);
                    if (Snap) turn = (int)(Math.Round(turn / 8.0) * 8);
                    moved.Heading = (byte)((before.Heading + turn) & 255);
                    break;
                case Tool.Scale:
                    var s = before.Scale * Math.Exp(-(now.Y - start.Y) / 200);
                    if (Snap) s = Math.Round(s * 10) / 10;
                    moved.Scale = (float)Math.Clamp(s, 0.1, 10);
                    break;
            }
            if (_markers.TryGetValue(moved.Id, out var model))
            {
                var (wx, wy) = WorldOf(moved);
                model.Transform = Place(Local(wx, wy, moved.Z), moved.Heading, Math.Clamp(moved.Scale, 0.1, 10));
            }
        }
        var first = _drag[0].Now; Status?.Invoke($"{first.Name}: {first.Cell} {first.X:0.0}, {first.Y:0.0}, {first.Z:0.0}, heading {first.Heading}, scale {first.Scale:0.00}");
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging && e.ChangedButton == MouseButton.Left) EndDrag();
        if (e.ChangedButton is MouseButton.Right or MouseButton.Middle) { _orbiting = _panning = false; if (Outlined.Count > 0) DrawOutlines(); } // sized for the new view
        if (!_dragging && IsMouseCaptured) ReleaseMouseCapture();
    }

    private void EndDrag()
    {
        _dragging = false; if (IsMouseCaptured) ReleaseMouseCapture();
        var changed = _drag.Where(d => d.Before.Cell != d.Now.Cell || d.Before.X != d.Now.X || d.Before.Y != d.Now.Y || d.Before.Z != d.Now.Z ||
                                       d.Before.Heading != d.Now.Heading || d.Before.Scale != d.Now.Scale).Select(d => d.Now).ToList();
        _drag = new();
        DrawOutlines(); // round the placements where they were let go
        if (changed.Count > 0) Moved?.Invoke(changed);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        Distance = Math.Clamp(Distance * Math.Pow(0.88, e.Delta / 120.0), 5, (Radius + 1) * Block * 1.5);
        UpdateCamera(); e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        _held.Add(e.Key);
        var step = Math.Max(2, Distance * 0.08) * Speed * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 4 : 1);
        double fx = Math.Sin(Yaw), fy = Math.Cos(Yaw);
        switch (e.Key)
        {
            case Key.W: FocusX += fx * step; FocusY += fy * step; break;
            case Key.S when !Keyboard.Modifiers.HasFlag(ModifierKeys.Control): FocusX -= fx * step; FocusY -= fy * step; break;
            case Key.A when !Keyboard.Modifiers.HasFlag(ModifierKeys.Control): FocusX -= fy * step; FocusY += fx * step; break; // Ctrl+A: the window selects
            case Key.D: FocusX += fy * step; FocusY -= fx * step; break;
            case Key.Q: FocusZ -= step * 0.5; UpdateCamera(); e.Handled = true; return;
            case Key.E: FocusZ += step * 0.5; UpdateCamera(); e.Handled = true; return;
            case Key.T: ToggleTop(); e.Handled = true; return;
            case Key.F when Selection.Count > 0 && Find(Selection.First()) is { } a: FocusOn(a); e.Handled = true; return;
            default: return;
        }
        FocusZ = GroundAt(FocusX, FocusY, FocusZ); Refresh(); e.Handled = true;
    }

    /// <summary>Draws this view into a picture (the --snapshot of the tests).</summary>
    public void Settle() { UpdateLayout(); Refresh(); UpdateLayout(); }
}
