using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace WorldCraft3;

/// <summary>
/// The Show strip at the foot of the 3D view (3.3.0): Objects, Assets, Portals, NPCs, Enemies and Items, each with its colour and how many of
/// them are in view. A chip turned on outlines every placement of its kind in view (SceneOutlines.cs), so it is easy to see and to click;
/// All turns every chip on or off (O). Select them (Ctrl+A) selects every outlined placement in view (with none outlined, every placement in
/// view), and right-clicking a chip selects that kind alone: Move, Rotate, Scale, Remove, Duplicate and the inspector then act on all of them.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly Dictionary<string, (ToggleButton Chip, TextBlock Text)> _showChips = new();
    private readonly ToggleButton _showAll = new() { Content = "All", Padding = new Thickness(8, 2, 8, 2),
        ToolTip = "O: outline every kind at once; again: none" };

    private UIElement ShowStrip()
    {
        var strip = new WrapPanel { Orientation = Orientation.Horizontal };
        strip.Children.Add(new TextBlock { Text = "SHOW", Foreground = Theme.Gold, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 0) });
        _showAll.Click += (_, _) => SetOutlined(_showAll.IsChecked == true ? SceneView.OutlineKinds.Select(k => k.Kind) : []);
        strip.Children.Add(_showAll);
        foreach (var (kind, label, colour, holds) in SceneView.OutlineKinds)
        {
            var paint = new SolidColorBrush(colour); paint.Freeze();
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Border { Width = 10, Height = 10, Background = paint, CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(text);
            var chip = new ToggleButton { Content = content, BorderBrush = paint, Padding = new Thickness(8, 2, 8, 2),
                ToolTip = $"{label}: {holds}. Click: outline them in the 3D view (click an outline or its pin to select the placement). " +
                          "Right-click: select all of them in view." };
            chip.Click += (_, _) =>
            {
                var kinds = _scene.Outlined.ToHashSet();
                if (chip.IsChecked == true) kinds.Add(kind); else kinds.Remove(kind);
                SetOutlined(kinds);
            };
            chip.MouseRightButtonUp += (_, e) => { SelectShown([kind]); e.Handled = true; };
            _showChips[kind] = (chip, text);
            strip.Children.Add(chip);
        }
        strip.Children.Add(Theme.Button("Select them", (_, _) => SelectShown(null),
            "Ctrl+A: select every outlined placement in view (with nothing outlined: every placement in view). Move, Rotate, Scale, Remove, " +
            "Duplicate and the inspector then act on all of them."));
        _scene.MarkersRebuilt += CountShown;
        return new Border
        {
            Child = strip, Background = Theme.Navy, CornerRadius = new CornerRadius(4), Opacity = .94, Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom
        };
    }

    /// <summary>Outlines the given kinds (and no others) in the 3D view.</summary>
    private void SetOutlined(IEnumerable<string> kinds)
    {
        _scene.Outlined.Clear();
        foreach (var kind in kinds) _scene.Outlined.Add(kind);
        foreach (var (kind, (chip, _)) in _showChips) chip.IsChecked = _scene.Outlined.Contains(kind);
        _showAll.IsChecked = _showChips.Keys.All(_scene.Outlined.Contains);
        _scene.DrawOutlines();
        if (_scene.Outlined.Count == 0) { Say("Outlines off."); return; }
        var inView = _scene.CountInView();
        var shown = SceneView.OutlineKinds.Where(k => _scene.Outlined.Contains(k.Kind)).Select(k => $"{k.Label} {inView.GetValueOrDefault(k.Kind)}");
        Say($"Outlined in view: {string.Join(", ", shown)}. Click an outline or its pin to select it; Ctrl+A selects them all.");
    }

    private void ToggleAllOutlines() => SetOutlined(_scene.Outlined.Count == _showChips.Count ? [] : SceneView.OutlineKinds.Select(k => k.Kind));

    /// <summary>Each chip says how many of its kind are in view.</summary>
    private void CountShown()
    {
        var inView = _scene.CountInView();
        foreach (var (kind, label, _, _) in SceneView.OutlineKinds)
            if (_showChips.TryGetValue(kind, out var chip)) chip.Text.Text = $"{label} {inView.GetValueOrDefault(kind):N0}";
    }

    /// <summary>Selects every placement in view of the given kinds; with none given, the outlined kinds, or with none outlined every placement in view.</summary>
    private void SelectShown(IReadOnlyCollection<string>? kinds)
    {
        var wanted = kinds ?? (_scene.Outlined.Count > 0 ? _scene.Outlined.ToList() : null);
        var ids = _scene.InView(wanted);
        var what = wanted is null ? "placements" : string.Join(", ", SceneView.OutlineKinds.Where(k => wanted.Contains(k.Kind)).Select(k => k.Label));
        if (ids.Count == 0) { Say($"No {what} in view: move the view there, or draw more of it (View blocks).", true); return; }
        _scene.Selection.Clear();
        foreach (var id in ids) _scene.Selection.Add(id);
        _scene.RebuildMarkers();
        OnSceneSelection();
        var locked = ids.Count(_scene.IsLocked);
        Say($"Selected {ids.Count:N0} {what} in view{(locked > 0 ? $" ({locked} locked: unlock them in the outliner to move them)" : "")}. " +
            "Move, Rotate, Scale, Remove, Duplicate and the inspector act on all of them; click empty ground to let go.");
    }
}
