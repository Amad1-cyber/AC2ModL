using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace WorldCraft3;

internal sealed partial class MainWindow
{
    private readonly TextBlock _viewportHud = new() { Foreground = Theme.Silver, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _networkState = new() { Foreground = Theme.Silver, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
    private string _worldState = "Editor project";

    private UIElement ViewportWithHud()
    {
        var grid = new Grid();
        grid.Children.Add(_scene);
        grid.Children.Add(new Border
        {
            Child = _viewportHud, Background = Theme.Navy, CornerRadius = new CornerRadius(4), Opacity = .94,
            Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
        });
        grid.Children.Add(ShowStrip()); // the Show strip at the foot of the view (ShowStrip.cs)
        _scene.CameraChanged += RefreshViewportHud;
        return grid;
    }

    private void RefreshViewportHud()
    {
        var (cell, x, y) = SceneView.CellAt(_scene.FocusX, _scene.FocusY);
        var editing = _scene.Tool == Tool.PortalDestination ? "Pick portal destination" :
            _readOnly ? "Read only" : _dirty ? "Unsaved edits" : _scene.Tool.ToString();
        _viewportHud.Text = $"{(_scene.TopView ? "Top" : "Perspective")}  ·  {editing}\n" +
            $"{cell[..4]}  ·  E {x:0.0}  N {y:0.0}  Z {_scene.FocusZ:0.0} m\n{_worldState}";
    }

    /// <summary>
    /// The Connection tab: whether this world's server is running and who is in it, how players reach the Legions world (this PC's loopback
    /// address, and the site's bridge for everyone else), and the live status from www.mod-ac2.net/legions. World Craft 1's direct UDP
    /// connection check is not here: the Legions world listens on this PC only and is reached through AC2ModL's encrypted bridge.
    /// </summary>
    private UIElement ConnectionPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(_networkState);
        panel.Children.Add(Theme.Heading("How players reach the Legions world"));
        panel.Children.Add(Theme.Note($"On this PC the game connects to 127.0.0.1, UDP {ConnectionPort} (AC2ModL's THIS PC choice). Everyone else joins through " +
            $"{LegionsLink.Host}/legions: AC2ModL's HOST ONLINE opens the world to it, and each player signs in with an account and PIN."));
        panel.Children.Add(Theme.Heading("Live world · Legions"));
        var card = LegionsLink.BuildCard(Window.GetWindow(panel), openLegions: null, out var refreshLegions);
        panel.Children.Add(card);
        panel.Children.Add(Theme.Button("Refresh Legions status", (_, _) => refreshLegions()));
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        refresh.Tick += (_, _) => ReadRuntimeConnection();
        Loaded += (_, _) => { ReadRuntimeConnection(); if (!_snapshotting) { refreshLegions(); refresh.Start(); } };
        Closed += (_, _) => refresh.Stop();
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The UDP port the AC2ModL launcher gives the local Legions world (LocalWorld.Port).</summary>
    private const int ConnectionPort = 9100;

    private void ReadRuntimeConnection()
    {
        _worldState = _world.Kind == CraftWorld.GameData ? "Editor project" : "No recent server update";
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(_world.Players) < TimeSpan.FromSeconds(8))
            {
                using var players = JsonDocument.Parse(File.ReadAllText(_world.Players));
                if (players.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var count = players.RootElement.GetArrayLength();
                    _worldState = $"Server active · {count} {(count == 1 ? "player" : "players")}";
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _worldState = "Server status unavailable"; }
        _networkState.Text = _worldState;
        RefreshViewportHud();
    }
}
