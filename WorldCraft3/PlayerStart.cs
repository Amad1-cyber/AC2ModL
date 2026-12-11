using System.Windows;
using System.Windows.Controls;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// The "P" player start (10 December 2026, your "add a P player start in the world editor to spawn all players at the area" and "all races must
/// start at P (if selected)"): P, or the toolbar's P button and a click on the ground, puts the start of all five races at that spot of the land
/// as it is drawn here (your terrain edits included), facing the way the view looks. The world file keeps it as five equal species starts, the
/// form every Legions engine already reads, so a world hosted by the Legions Server Tool sends every new character there. Clear P gives each
/// race its own original start back.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly TextBlock _startState = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 6) };

    /// <summary>A start stands this far above the ground it is put on, as the engine stands people (SurfacePlacement.Ground).</summary>
    private const double StartLift = 0.05;

    /// <summary>The start every race shares (the P start), or null when the races do not all start at one spot.</summary>
    private CraftPoint? SharedStart()
    {
        CraftPoint? first = null;
        foreach (var species in CraftWorld.Species)
        {
            if (!_document.PlayerStarts.TryGetValue(species, out var at)) return null;
            if (first is null) first = at;
            else if (at.CellId != first.CellId || at.X != first.X || at.Y != first.Y || at.Z != first.Z || at.Heading != first.Heading) return null;
        }
        return first;
    }

    /// <summary>The races with no start of their own while others have one: they would begin at the game's own start (Arwic).</summary>
    private List<string> StartGaps() =>
        _document.PlayerStarts.Count == 0 ? [] : CraftWorld.Species.Where(s => !_document.PlayerStarts.ContainsKey(s)).ToList();

    private static (double X, double Y) WorldOf(CraftPoint point) =>
        ((point.CellId >> 24) * Terrain.Block + point.X, ((point.CellId >> 16) & 255) * Terrain.Block + point.Y);

    private static bool OutdoorStart(CraftPoint point) => (point.CellId & 0xFFFF) is > 0 and <= 64;

    /// <summary>The marks the 3D view draws: one P where every race starts, else one pillar per distinct species start.</summary>
    private IEnumerable<(double X, double Y, double Z, byte Heading, bool All)> StartMarks()
    {
        if (SharedStart() is { } shared)
        {
            if (OutdoorStart(shared)) { var (x, y) = WorldOf(shared); yield return (x, y, shared.Z, shared.Heading, true); }
            yield break;
        }
        foreach (var point in _document.PlayerStarts.Values.Where(OutdoorStart).DistinctBy(p => (p.CellId, p.X, p.Y, p.Z)))
        { var (x, y) = WorldOf(point); yield return (x, y, point.Z, point.Heading, false); }
    }

    /// <summary>The key P: the start of every race at the ground under the mouse; with the mouse elsewhere, the next ground click sets it.</summary>
    private void PlayerStartKey()
    {
        if (_readOnly) { Say("Read only.", true); return; }
        if (_scene.GroundAtMouse() is { } ground) { SetSharedStart(ground.X, ground.Y, ground.Z); return; }
        StartPlacingStart();
    }

    /// <summary>The P tool: the next click on the ground puts every race's start there (Esc stops).</summary>
    private void StartPlacingStart()
    {
        if (_readOnly) { Say("Read only.", true); SetTool(Tool.Select); return; }
        SetTool(Tool.Start);
        Say("Player start: click the ground where every race begins (or point at it and press P). Esc stops.");
    }

    /// <summary>Puts the start of all five races at a point of the land (world metres), facing the way the view looks.</summary>
    private void SetSharedStart(double wx, double wy, double wz)
    {
        if (_readOnly) { Say("Read only.", true); return; }
        var ground = _scene.Land?.SurfaceHeight(wx, wy) ?? wz;
        var (cell, x, y) = SceneView.CellAt(wx, wy);
        // A heading is a 255th of a turn clockwise from north, as the engine and the view turn a placement (Scene.Place); the camera's yaw turns the same way.
        var yaw = (_scene.Yaw % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI);
        var point = new CraftPoint { Cell = cell, X = x, Y = y, Z = (float)Math.Round(ground + StartLift, 2), Heading = (byte)((int)Math.Round(yaw * 255 / (2 * Math.PI)) % 255) };
        ValidateStart(point);
        PushUndo();
        foreach (var species in CraftWorld.Species) _document.PlayerStarts[species] = CraftDocument.Clone(point);
        SetTool(Tool.Select);
        ShowStart(); _scene.DrawStarts();
        Dirty($"P: every race starts at {point.Cell} {point.X:0.0}, {point.Y:0.0}, {point.Z:0.0} m. Save, then Save to AC2Worlds… for the Server Tool. " +
              "It applies to new characters.");
    }

    /// <summary>Clear P: each race's own original start again.</summary>
    private void ClearSharedStart()
    {
        if (_readOnly) { Say("Read only.", true); return; }
        if (_document.PlayerStarts.Count == 0) { Say("Every race already has its original start."); return; }
        PushUndo(); _document.PlayerStarts.Clear(); ShowStart(); _scene.DrawStarts();
        Dirty("P cleared: each race has its original start again.");
    }

    /// <summary>The Starts tab's line about the P start and the races left without a start.</summary>
    private void ShowStartState()
    {
        var gaps = StartGaps();
        _startState.Text = SharedStart() is { } shared
            ? $"P is set: every race starts at {shared.Cell} {shared.X:0.0}, {shared.Y:0.0}, {shared.Z:0.0} m."
            : gaps.Count > 0
                ? $"{string.Join(", ", gaps)} {(gaps.Count == 1 ? "has" : "have")} no start here and would begin at the game's own start (Arwic). Press P on the land to start every race in one place."
                : _document.PlayerStarts.Count == 0 ? "No P: every race has its original start. Press P on the land to start every race there." :
                  "Each race has its own start here.";
        _startState.Foreground = gaps.Count > 0 ? Theme.Ember : Theme.Silver;
    }

    /// <summary>
    /// Starts sitting on the land follow it when the land is reshaped (the heights of the land before the edit are those of the view now).
    /// Returns the species whose start was on the ground, to put back on it after the edit with <see cref="Reground"/>.
    /// </summary>
    private List<string> StartsOnGround() => _document.PlayerStarts
        .Where(p => OutdoorStart(p.Value) && _scene.Land?.SurfaceHeight(WorldOf(p.Value).X, WorldOf(p.Value).Y) is { } g && Math.Abs(p.Value.Z - g) < 0.5)
        .Select(p => p.Key).ToList();

    /// <summary>
    /// Puts starts back on the ground: those in <paramref name="species"/> (they stood on it before the land changed), and any start that is
    /// under the land (a new world's start keeps the height of the game's own land until it is moved). Returns how many moved.
    /// </summary>
    private int Reground(IEnumerable<string>? species = null)
    {
        var follow = species?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var moved = 0;
        foreach (var (name, point) in _document.PlayerStarts.ToList())
        {
            if (!OutdoorStart(point) || _scene.Land?.SurfaceHeight(WorldOf(point).X, WorldOf(point).Y) is not { } ground) continue;
            if (!follow.Contains(name) && point.Z >= ground - 0.25) continue;
            var z = (float)Math.Round(ground + StartLift, 2);
            if (Math.Abs(point.Z - z) < 0.01) continue;
            var copy = CraftDocument.Clone(point); copy.Z = z; _document.PlayerStarts[name] = copy; moved++;
        }
        return moved;
    }

    /// <summary>The Starts tab: the P start for every race, then one species' start.</summary>
    private UIElement StartsPanel()
    {
        var starts = new DockPanel();
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top); starts.Children.Add(top);
        top.Children.Add(Theme.Heading("P · player start"));
        top.Children.Add(Theme.Note("Press P with the mouse over the land (or the toolbar's P, then click the ground): every race's new characters start there, " +
                                    "facing the way you look. The gold P in the view marks it."));
        var pRow = new WrapPanel();
        var place = Theme.Button("P: set on the ground…", (_, _) => StartPlacingStart(), "Then click the ground in the 3D view");
        var clear = Theme.Button("Clear P", (_, _) => ClearSharedStart(), "Each race gets its original start back");
        place.IsEnabled = clear.IsEnabled = !_readOnly;
        pRow.Children.Add(place); pRow.Children.Add(clear);
        top.Children.Add(pRow);
        top.Children.Add(_startState);
        top.Children.Add(Theme.Heading("One species"));
        top.Children.Add(Theme.Note("Where a new character of one species first appears (P sets all five at once)."));
        top.Children.Add(_species);
        var row = new WrapPanel();
        row.Children.Add(Theme.Button("Set to selection", (_, _) => Safely(() => SetStart(_scene.Selection.Count > 0 ? Row(_scene.Selection.First())?.Point : null))));
        row.Children.Add(Theme.Button("Set to last ground click", (_, _) => Safely(() => SetStart(_scene.LastGround is { } g ? Point(g.X, g.Y, g.Z) : null))));
        row.Children.Add(Theme.Button("Original start", (_, _) => { PushUndo(); _document.PlayerStarts.Remove((string)_species.SelectedItem); ShowStart(); _scene.DrawStarts(); Dirty("Original start restored."); }));
        top.Children.Add(row);
        starts.Children.Add(_start);
        return starts;
    }
}
