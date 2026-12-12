using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>A kind of placement the world has, offered by the asset browser (one row per kind and name).</summary>
internal sealed record AssetEntry(string Kind, string Name, CraftActor Template, int Count)
{
    public override string ToString() => $"{Name}  ·  {Kind}  ·  {Count} placed";
}

/// <summary>
/// World Craft's main window (0.5.4): the outliner and asset browser on the left, the 3D view in the middle, the inspector and the
/// world's tools (spawner, area clearing, groups, climate, species starts, history) on the right. Saving writes the world's World
/// Craft document; its server applies placements within 2 seconds.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private readonly CraftWorld _world;
    private readonly EditLock? _lock;
    private readonly bool _readOnly;
    private CraftDocument _document;
    private List<CraftActor> _catalog = new();
    private Dictionary<string, CraftActor> _rows = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<ushort, List<CraftActor>> _byBlock = new();
    private HashSet<string> _editedIds = new(StringComparer.OrdinalIgnoreCase), _hiddenIds = new(StringComparer.OrdinalIgnoreCase),
        _lockedIds = new(StringComparer.OrdinalIgnoreCase);
    private List<AssetEntry> _assetsAll = new();
    private readonly Stack<string> _undo = new(), _redo = new();
    private bool _dirty;
    private string? _savedAs;                   // the name this world was last saved under (or loaded from) in AC2Worlds
    private CraftActor? _editing;
    private CraftActor? _placing;
    private CraftPrefab? _placingPrefab;

    private readonly SceneView _scene = new();
    private readonly EditorAudio _audio;
    private string _previewFolder;
    private readonly ComboBox _previewSounds = new() { IsEditable = true, IsTextSearchEnabled = true, Margin = new Thickness(4) };
    private readonly CheckBox _ambience = new() { Content = "Ambience", ToolTip = "Play outdoor ambience while editing" };
    private readonly CheckBox _effects = new() { Content = "Sound effects", ToolTip = "Play editor cues and audition game sounds" };
    private readonly TabControl _leftTabs = new(), _rightTabs = new();
    private bool _snapshotting;
    private readonly Inspector _inspector = new(), _climate = new(), _start = new();
    private readonly TreeView _tree = new();
    private readonly TextBox _search = new() { Margin = new Thickness(2) };
    private readonly ListBox _assets = new(), _prefabs = new(), _history = new();
    private readonly TextBox _assetSearch = new() { Margin = new Thickness(2) };
    private readonly TextBlock _status = new() { Margin = new Thickness(10, 4, 10, 4), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _counts = new() { Margin = new Thickness(10, 4, 10, 4), Foreground = Theme.Dim };
    private readonly ComboBox _species = new() { ItemsSource = CraftWorld.Species, SelectedIndex = 0 };
    private readonly ComboBox _groups = new();
    private readonly ComboBox _clearKind = new() { ItemsSource = new[] { "Prop", "NPC", "Enemy", "Portal", "Lifestone", "All" }, SelectedIndex = 0 };
    private readonly TextBox _spawnCount = new() { Text = "6", Width = 50 }, _spawnRadius = new() { Text = "12", Width = 50 },
        _spawnScale = new() { Text = "10", Width = 50 }, _clearRadius = new() { Text = "20", Width = 50 };
    private readonly CheckBox _randomHeading = new() { Content = "Random heading", IsChecked = true };
    private readonly Dictionary<Tool, ToggleButton> _toolButtons = new();

    public MainWindow(CraftWorld world, bool viewOnly = false)
    {
        _world = world;
        _previewFolder = world.GameFolder;
        _audio = new EditorAudio(_scene.GroundType);
        // A picture (--snapshot) takes no lock and writes nothing.
        _lock = viewOnly ? null : new EditLock(world.CraftFile); _readOnly = viewOnly || _lock?.Held != true;
        _document = CraftDocument.Load(world.CraftFile);
        _scene.Extent = _document.Editor.Extent;
        Title = $"World Craft 3 · {world.Title} · {AppInfo.Label}"; Width = 1500; Height = 900; MinWidth = 1100; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = Layout();
        LoadRuntime(); RefreshAll();
        FocusStart();
        _scene.SelectionChanged += OnSceneSelection;
        _scene.Moved += moved => Safely(() => Commit(moved, $"Moved {moved.Count} placement(s)."));
        _scene.GroundClicked += (x, y, z) => Safely(() =>
        {
            switch (_scene.Tool)
            {
                case Tool.Start: SetSharedStart(x, y, z); break;
                case Tool.PortalDestination: PickPortalLanding(x, y); break;
                case Tool.Place: PlaceAt(x, y, z); break;
            }
        });
        _scene.Starts = StartMarks;
        _scene.Status += text => _status.Text = text;
        _inspector.Changed += property => Safely(() => InspectorChanged(property));
        _climate.Changed += _ => Safely(() =>
        {
            if (_climate.Target is not CraftClimate climate) return;
            climate.Validate(); PushUndo(); _document.Climate = CraftDocument.Clone(climate); Dirty("Climate changed. Save, then Apply climate to a Legions client copy.");
        });
        _start.Changed += _ => Safely(() =>
        {
            if (_start.Target is not CraftPoint point) return;
            ValidateStart(point); PushUndo(); _document.PlayerStarts[(string)_species.SelectedItem] = CraftDocument.Clone(point); ShowStartState(); _scene.DrawStarts(); Dirty("Start changed.");
        });
        _species.SelectionChanged += (_, _) => ShowStart();
        KeyDown += OnKeyDown;
        Closing += (_, e) =>
        {
            if (!_dirty || _readOnly) return;
            var answer = MessageBox.Show(this, "Save your world changes before closing?", "World Craft", MessageBoxButton.YesNoCancel);
            if (answer == MessageBoxResult.Cancel) e.Cancel = true;
            else if (answer == MessageBoxResult.Yes) { try { Save(); } catch (Exception ex) { MessageBox.Show(this, ex.Message); e.Cancel = true; } }
        };
        Closed += (_, _) => { _audio.Dispose(); _scene.Models?.Dispose(); _lock?.Dispose(); };
        Say(viewOnly ? "View only." : _readOnly ? $"Read only: {_lock?.Other} is editing this world. Close their editor to edit it here." :
            world.Kind == CraftWorld.GameData ? "A game folder: no server reads its edits. Edit here, then Send to world… puts them into the Legions world." :
            world.IsLegions ? "THE LEGIONS WORLD: saving changes it for everyone on it within 2 seconds." :
            "Right-drag orbits, middle-drag pans, the wheel zooms, WASD flies, T is the top view. Save applies in 2 seconds.");
    }

    // ---- layout ---------------------------------------------------------------------------------------------------------------

    private UIElement Layout()
    {
        var root = new DockPanel();
        var bar = new WrapPanel { Background = Theme.Panel };
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);
        void Add(UIElement e) => bar.Children.Add(e);
        Add(Theme.Button("New world…", (_, _) => Safely(CreateWorld)));
        var save = Theme.Button("Save", (_, _) => Safely(Save), "Ctrl+S: write the world; its server applies it within 2 seconds");
        save.IsEnabled = !_readOnly;
        Add(save);
        var live = new Button { Content = "Update world", Background = Theme.Royal, ToolTip = "Ctrl+U: save, and put your changes live in the running world (it confirms)", IsEnabled = !_readOnly };
        live.Click += async (_, _) => { live.IsEnabled = false; try { await UpdateWorld(); } finally { live.IsEnabled = !_readOnly; } };
        Add(live);
        var send = new Button { Content = "Send to world…", ToolTip = "Put this world's placement edits and species starts into another world (the Legions world or a project); it asks for that world's password", IsEnabled = !_readOnly };
        send.Click += async (_, _) => { send.IsEnabled = false; try { await SendToWorld(); } finally { send.IsEnabled = !_readOnly; } };
        Add(send);
        Add(Theme.Button("Save to AC2Worlds…", (_, _) => Safely(SaveToWorlds),
            $"Save the world as it is in the editor in {SavedWorlds.Root}, for the Legions Server Tool to host (NEW WORLD… or LOAD WORLD… there)"));
        var load = Theme.Button("Load from AC2Worlds…", (_, _) => Safely(LoadFromWorlds),
            "Bring a world saved in AC2Worlds into the editor in place of this one's edits (Undo takes it back; Save puts it in this world)");
        load.IsEnabled = !_readOnly;
        Add(load);
        Add(Theme.Button("Undo", (_, _) => Undo(), "Ctrl+Z")); Add(Theme.Button("Redo", (_, _) => Redo(), "Ctrl+Y"));
        Add(new Separator());
        foreach (var (tool, text, tip) in new[] { (Tool.Select, "Select", "1: click to select, Ctrl+click to add"), (Tool.Move, "Move", "2: drag over the ground; hold X or Y for one axis, Z for height"),
                     (Tool.Rotate, "Rotate", "3: drag sideways to turn"), (Tool.Scale, "Scale", "4: drag up or down to size") })
        {
            var b = new ToggleButton { Content = text, ToolTip = tip }; b.Click += (_, _) => SetTool(tool); _toolButtons[tool] = b; Add(b);
        }
        var startTool = new ToggleButton { Content = "P · Player start", IsEnabled = !_readOnly,
            ToolTip = "P: every race starts where you click the ground (or press P with the mouse over the land). Esc stops." };
        startTool.Click += (_, _) => StartPlacingStart(); _toolButtons[Tool.Start] = startTool; Add(startTool);
        Add(PortalCreatorButton());
        var snap = new CheckBox { Content = "Snap", VerticalAlignment = VerticalAlignment.Center, ToolTip = "Round moves to the grid, turns to 1/32 of a circle, sizes to 0.1" };
        snap.Click += (_, _) => _scene.Snap = snap.IsChecked == true; Add(snap);
        Add(Cycle("Grid", [0.5, 1, 2, 5, 10], 1, v => _scene.Grid = v, v => $"{v:0.#} m", "The grid Snap rounds moves to"));
        Add(new Separator());
        Add(Theme.Button("Top view", (_, _) => _scene.ToggleTop(), "T: orthographic view from above"));
        Add(Cycle("Speed", [1, 4, 16], 0, v => _scene.Speed = v, v => $"{v:0}x", "How fast WASD flies (Shift: four times faster)"));
        Add(Cycle("View", [1, 2, 3, 5], 2, v => { _scene.Radius = (int)v; _scene.Refresh(); }, v => $"{v:0} block{(v == 1 ? "" : "s")}",
            "Landblocks drawn round the focus in every direction (160 m each)"));
        var models = new CheckBox { Content = "Game models", IsChecked = true, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Preview nearby placements using the models and base textures from this world's game folder" };
        models.Click += (_, _) => { _scene.ShowModels = models.IsChecked == true; _scene.RebuildMarkers(); }; Add(models);
        var grass = new CheckBox { Content = "Grass", IsChecked = true, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Draw 3D ground cover on grass and forest-floor terrain" };
        grass.Click += (_, _) => { _scene.ShowGrass = grass.IsChecked == true; _scene.DrawGrass(); }; Add(grass);
        _ambience.VerticalAlignment = VerticalAlignment.Center;
        _ambience.Click += (_, _) => Safely(() => _audio.SetAmbience(_ambience.IsChecked == true));
        Add(_ambience);
        var indoor = new CheckBox { Content = "Indoor too", VerticalAlignment = VerticalAlignment.Center, ToolTip = "Also show dungeon and building placements of the landblocks in view" };
        indoor.Click += (_, _) => { _scene.ShowIndoor = indoor.IsChecked == true; _scene.RebuildMarkers(); _scene.DrawRegions(); }; Add(indoor);
        var gridLines = new CheckBox { Content = "Landblocks", VerticalAlignment = VerticalAlignment.Center, ToolTip = "Draw the landblocks' edges (160 m apart) on the land" };
        gridLines.Click += (_, _) => { _scene.ShowGrid = gridLines.IsChecked == true; _scene.DrawLayers(); }; Add(gridLines);
        var density = new CheckBox { Content = "Density", VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Tint each landblock by what it holds (creatures weigh most): green quiet, red crowded, where the server works hardest" };
        density.Click += (_, _) => { _scene.ShowDensity = density.IsChecked == true; _scene.DrawLayers(); }; Add(density);
        Add(new Separator());
        Add(Theme.Button("Focus", (_, _) => FocusSelected(), "F: centre the view on the selection"));
        Add(Theme.Button("Find player", (_, _) => Safely(FindPlayer), "Centre on the first player in this world"));
        Add(Theme.Button("Place at player", (_, _) => Safely(PlaceAtPlayer)));
        Add(Theme.Button("Duplicate", (_, _) => Safely(Duplicate), "Ctrl+D"));
        Add(Theme.Button("Remove", (_, _) => Safely(RemoveSelected), "Delete: take the selection out of the world"));
        Add(Theme.Button("Reset", (_, _) => Safely(ResetSelected), "Back to the world's own placement"));
        Add(new Separator());
        Add(Theme.Button("Re-read world", (_, _) => Safely(Reread), "Read this world's land and placements again from its game data (a server engine of build 161 or later)"));
        Add(LegionsLink.ToolbarButton());
        Add(new Separator());
        var version = new Button { Content = AppInfo.Label, Foreground = Theme.Gold, FontWeight = FontWeights.SemiBold,
            ToolTip = $"{AppInfo.Name} {AppInfo.Label}: the version counts releases with new features, the build counts every build published. Click for what each version brought." };
        version.Click += (_, _) => MessageBox.Show(this,
            $"{AppInfo.Name}\nVersion {AppInfo.Number} · Build {AppInfo.Build}\n\n" +
            string.Join("\n\n", AppInfo.History.Select(h => $"v{h.Version} ({h.Builds}): {h.What}")),
            $"World Craft 3 {AppInfo.Label}", MessageBoxButton.OK, MessageBoxImage.Information);
        Add(version);

        var status = new DockPanel { Background = Theme.Panel };
        DockPanel.SetDock(_counts, Dock.Right); status.Children.Add(_counts); status.Children.Add(_status);
        DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status);

        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        main.ColumnDefinitions.Add(new ColumnDefinition());
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        var left = _leftTabs; Grid.SetColumn(left, 0); main.Children.Add(left);
        main.Children.Add(Splitter(1)); main.Children.Add(Splitter(3));
        var viewport = ViewportWithHud(); Grid.SetColumn(viewport, 2); main.Children.Add(viewport);
        var right = _rightTabs; Grid.SetColumn(right, 4); main.Children.Add(right);
        root.Children.Add(main);

        // Outliner
        var outliner = new DockPanel();
        var searchRow = new DockPanel(); searchRow.Children.Add(new TextBlock { Text = "Search ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        searchRow.Children.Add(_search); DockPanel.SetDock(searchRow, Dock.Top); outliner.Children.Add(searchRow);
        _search.TextChanged += (_, _) => RefreshTree();
        VirtualizingPanel.SetIsVirtualizing(_tree, true); outliner.Children.Add(_tree);
        _tree.SelectedItemChanged += (_, _) => { if (_tree.SelectedItem is TreeViewItem { Tag: string id }) SelectOnly(id, focus: false); };
        _tree.MouseDoubleClick += (_, _) => FocusSelected();
        left.Items.Add(new TabItem { Header = "Outliner", Content = outliner });

        // Assets and prefabs
        var assets = new DockPanel();
        var assetHead = new StackPanel(); DockPanel.SetDock(assetHead, Dock.Top); assets.Children.Add(assetHead);
        assetHead.Children.Add(Theme.Note("Every kind of prop, NPC, enemy, portal and lifestone this world has. Choose one, press Place, then click the ground (Esc stops)."));
        assetHead.Children.Add(_assetSearch); _assetSearch.TextChanged += (_, _) => FilterAssets();
        var placeRow = new WrapPanel(); placeRow.Children.Add(Theme.Button("Place", (_, _) => StartPlacing())); placeRow.Children.Add(_randomHeading); assetHead.Children.Add(placeRow);
        var prefabBox = new StackPanel(); DockPanel.SetDock(prefabBox, Dock.Bottom); assets.Children.Add(prefabBox);
        prefabBox.Children.Add(Theme.Heading("Prefabs"));
        _prefabs.Height = 130; prefabBox.Children.Add(_prefabs);
        var prefabRow = new WrapPanel();
        prefabRow.Children.Add(Theme.Button("Save selection as prefab", (_, _) => Safely(SavePrefab)));
        prefabRow.Children.Add(Theme.Button("Place prefab", (_, _) => StartPlacingPrefab()));
        prefabRow.Children.Add(Theme.Button("Delete", (_, _) => Safely(DeletePrefab)));
        prefabBox.Children.Add(prefabRow);
        VirtualizingPanel.SetIsVirtualizing(_assets, true); assets.Children.Add(_assets);
        left.Items.Add(new TabItem { Header = "Assets", Content = assets });
        left.Items.Add(new TabItem { Header = "Regions", Content = RegionsPanel() });
        left.Items.Add(new TabItem { Header = "Create", Content = CreatePanel() });
        left.Items.Add(new TabItem { Header = "Quests", Content = QuestsPanel() });
        left.Items.Add(new TabItem { Header = "Items", Content = ItemsPanel() });

        // Inspector and tools
        right.Items.Add(new TabItem { Header = "Inspector", Content = _inspector });
        right.Items.Add(new TabItem { Header = "Tools", Content = ToolsPanel() });
        right.Items.Add(new TabItem { Header = "Preview", Content = PreviewPanel() });
        right.Items.Add(new TabItem { Header = "Land", Content = LandPanel() });
        right.Items.Add(new TabItem { Header = "Connection", Content = ConnectionPanel() });
        var climate = new DockPanel();
        var apply = Theme.Button("Apply climate to a Legions client copy", async (_, _) => await ApplyClimate(),
            "Writes the fog, light, rain and wind into World Craft 3's copy of the Legions client (made on first use; the installed game is never edited). Close the game first. Other players need the same copy.");
        DockPanel.SetDock(apply, Dock.Bottom); climate.Children.Add(apply); climate.Children.Add(_climate);
        right.Items.Add(new TabItem { Header = "Climate", Content = climate });
        right.Items.Add(new TabItem { Header = "Starts", Content = StartsPanel() });
        var history = new DockPanel();
        var historyTop = new StackPanel(); DockPanel.SetDock(historyTop, Dock.Top); history.Children.Add(historyTop);
        historyTop.Children.Add(Theme.Note("Every save keeps the version before it. Restore one into the editor, then Save to put it back in the world."));
        historyTop.Children.Add(Theme.Button("Restore selected version", (_, _) => Safely(RestoreVersion)));
        history.Children.Add(_history);
        right.Items.Add(new TabItem { Header = "History", Content = history });
        SetTool(Tool.Select);
        return root;
    }

    /// <summary>A button that steps through its values on each click (left) or back (right).</summary>
    private static Button Cycle(string name, double[] values, int start, Action<double> set, Func<double, string> show, string tip)
    {
        var index = start; var button = new Button { ToolTip = tip + ". Click for the next, right-click for the previous." };
        void Show() { button.Content = $"{name} {show(values[index])}"; }
        button.Click += (_, _) => { index = (index + 1) % values.Length; Show(); set(values[index]); };
        button.MouseRightButtonUp += (_, e) => { index = (index + values.Length - 1) % values.Length; Show(); set(values[index]); e.Handled = true; };
        Show(); return button;
    }

    private static GridSplitter Splitter(int column)
    {
        var s = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Line, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(s, column); return s;
    }

    private UIElement ToolsPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(6) };
        panel.Children.Add(Theme.Heading("Spawner"));
        panel.Children.Add(Theme.Note("Copies of the selected placement round it: an enemy camp, a herd, a grove of props. Each copy keeps its level, health, damage, " +
            "perception, tether and respawn time."));
        panel.Children.Add(Row("Copies", _spawnCount)); panel.Children.Add(Row("Within metres", _spawnRadius)); panel.Children.Add(Row("Size varies ±%", _spawnScale));
        panel.Children.Add(Theme.Button("Spawn round the selection", (_, _) => Safely(Spawn)));
        panel.Children.Add(Theme.Heading("Clear an area"));
        panel.Children.Add(Theme.Note("Takes out every placement of a kind within a radius of the selection (or the last ground click)."));
        panel.Children.Add(Row("Kind", _clearKind)); panel.Children.Add(Row("Radius metres", _clearRadius));
        panel.Children.Add(Theme.Button("Remove them", (_, _) => Safely(ClearArea)));
        panel.Children.Add(Theme.Heading("Groups"));
        panel.Children.Add(Theme.Note("Named sets of placements, for selecting and finding them together (the editor's own; players see no difference)."));
        panel.Children.Add(_groups);
        var row = new WrapPanel();
        row.Children.Add(Theme.Button("Add selection to group…", (_, _) => Safely(AddToGroup)));
        row.Children.Add(Theme.Button("Select group", (_, _) => Safely(SelectGroup)));
        row.Children.Add(Theme.Button("Delete group", (_, _) => Safely(DeleteGroup)));
        panel.Children.Add(row);
        panel.Children.Add(Theme.Heading("Hide and lock"));
        var hideRow = new WrapPanel();
        hideRow.Children.Add(Theme.Button("Hide selection", (_, _) => Safely(() => Flag(_document.Editor.Hidden, true, "hidden"))));
        hideRow.Children.Add(Theme.Button("Show all", (_, _) => Safely(() => { PushUndo(); _document.Editor.Hidden.Clear(); Dirty("Everything shown."); RefreshAll(); })));
        hideRow.Children.Add(Theme.Button("Lock selection", (_, _) => Safely(() => Flag(_document.Editor.Locked, true, "locked"))));
        hideRow.Children.Add(Theme.Button("Unlock selection", (_, _) => Safely(() => Flag(_document.Editor.Locked, false, "unlocked"))));
        panel.Children.Add(hideRow);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static UIElement Row(string label, FrameworkElement editor)
    {
        var p = new DockPanel { Margin = new Thickness(2) };
        p.Children.Add(new TextBlock { Text = label, Width = 120, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Dim });
        p.Children.Add(editor); return p;
    }

    // ---- data -----------------------------------------------------------------------------------------------------------------

    private UIElement PreviewPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Theme.Heading("Preview graphics"));
        var sources = CraftWorld.GameSources(_world.GameFolder);
        var choices = new ComboBox { ItemsSource = sources, Margin = new Thickness(4), SelectedIndex = sources.Count > 0 ? 0 : -1 };
        if (!CraftWorld.IsGameFolder(_previewFolder) && choices.SelectedItem is CraftWorld.GameSource first) _previewFolder = first.Folder;
        choices.SelectionChanged += (_, _) => Safely(() =>
        {
            if (choices.SelectedItem is not CraftWorld.GameSource selected) return;
            _previewFolder = selected.Folder;
            OpenPreviewAssets();
            _scene.ReloadLandscape();
            Say($"Preview game data set to {selected.Name}.");
        });
        panel.Children.Add(choices);
        panel.Children.Add(Theme.Button("Choose preview folder…", (_, _) => Safely(() =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a Legions game folder (with portal.dat and cell_1.dat)" };
            if (dialog.ShowDialog(this) != true) return;
            if (!CraftWorld.IsGameFolder(dialog.FolderName)) throw new InvalidDataException("The folder needs portal.dat and cell_1.dat.");
            var source = new CraftWorld.GameSource(Path.GetFileName(dialog.FolderName), dialog.FolderName);
            if (sources.FirstOrDefault(s => string.Equals(s.Folder, source.Folder, StringComparison.OrdinalIgnoreCase)) is { } found)
                choices.SelectedItem = found;
            else
            {
                choices.ItemsSource = null; sources.Add(source); choices.ItemsSource = sources; choices.SelectedItem = source;
            }
        })));
        panel.Children.Add(Theme.Heading("Audio"));
        _effects.Click += (_, _) => _audio.SetEffects(_effects.IsChecked == true);
        panel.Children.Add(_effects);
        panel.Children.Add(Theme.Note("Game sound (hex record ID)"));
        panel.Children.Add(_previewSounds);
        panel.Children.Add(Theme.Button("Play sound", (_, _) => Safely(() =>
        {
            if (!uint.TryParse(_previewSounds.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
                throw new InvalidDataException("Choose or enter a game sound record.");
            _effects.IsChecked = true;
            _audio.SetEffects(true);
            if (!_audio.PlayEffect(id)) throw new InvalidDataException("This game sound is unavailable or uses an unsupported format.");
        })));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void OpenPreviewAssets()
    {
        var previous = _scene.Models;
        _scene.Models = NativeModels.Open(_world with { GameFolder = _previewFolder });
        _audio.SwitchSource(_scene.Models);
        previous?.Dispose();
        _previewSounds.ItemsSource = _audio.SoundIds.ToArray();
        _previewSounds.SelectedIndex = _previewSounds.Items.Count > 0 ? 0 : -1;
        RefreshLandMaterials();
    }

    private void CreateWorld()
    {
        if (NewWorldDialog.Create(this, _world.GameFolder) is not { } world) return;
        var path = Environment.ProcessPath ?? throw new IOException("World Craft's program path is unavailable.");
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(Path.GetDirectoryName(world.CraftFile)!);
        using var process = Process.Start(start);
    }

    private void LoadRuntime()
    {
        _catalog = File.Exists(_world.Catalog) ? JsonSerializer.Deserialize<List<CraftActor>>(File.ReadAllText(_world.Catalog)) ?? new() : new();
        _portalMapPlaces = null;
        OpenPreviewAssets();
        _scene.Land = Terrain.Load(_world.TerrainFile);
        RefreshLandEdits();
        var itemPath = Path.Combine(_world.Runtime, "merchant-items.json");
        _itemCatalog = File.Exists(itemPath) ? JsonSerializer.Deserialize<CraftMerchantCatalog>(File.ReadAllText(itemPath)) : null;
        _scene.ItemModel = definition => _itemCatalog?.Details?.GetValueOrDefault(definition)?.Model ?? 0;
        RefreshItems();
        _assetsAll = _catalog.GroupBy(a => (a.Kind, a.Name)).Select(g => new AssetEntry(g.Key.Kind, g.Key.Name, g.First(), g.Count()))
            .OrderBy(a => a.Kind).ThenBy(a => a.Name).ToList();
        _scene.ActorsIn = key => _byBlock.TryGetValue(key, out var list) ? list : [];
        _scene.Regions = () => _document.Regions;
        _scene.Find = Row; _scene.IsHidden = _hiddenIds.Contains; _scene.IsLocked = id => _lockedIds.Contains(id); _scene.IsChanged = id => _editedIds.Contains(id);
        if (_catalog.Count == 0)
            Say("This world's placements have not been read yet: Re-read world reads them from its game data (or start the world once). " +
                "Its saved edits, climate and starts can be changed meanwhile.", true);
    }

    private CraftActor? Row(string id) => _rows.GetValueOrDefault(id);

    private void RebuildRows()
    {
        _rows = _catalog.ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
        foreach (var a in _document.Actors) _rows[a.Id] = a;
        if (_document.Editor.Extent is { } extent)
            _rows = _rows.Where(entry => extent.Contains(entry.Value.Point.CellId)).ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
        _byBlock = _rows.Values.GroupBy(a => (ushort)(a.Point.CellId >> 16)).ToDictionary(g => g.Key, g => g.ToList());
        _editedIds.Clear(); _editedIds.UnionWith(_document.Actors.Select(a => a.Id));
        _hiddenIds.Clear(); _hiddenIds.UnionWith(_document.Editor.Hidden);
        _lockedIds.Clear(); _lockedIds.UnionWith(_document.Editor.Locked);
    }

    private void RefreshAll()
    {
        if (_scene.Extent != _document.Editor.Extent)
        {
            _scene.Extent = _document.Editor.Extent;
            _scene.ReloadLandscape();
        }
        RebuildRows(); RefreshTree(); FilterAssets(); RefreshPrefabs(); RefreshGroups(); RefreshHistory(); RefreshRegions(); RefreshQuests(); RefreshLandEdits();
        _climate.Show(CraftDocument.Clone(_document.Climate)); ShowStart(); ShowInspector(); _scene.RebuildMarkers(); Counts();
    }

    private void Counts()
    {
        _counts.Text = $"{_rows.Count:N0} placements · {_document.Actors.Count:N0} edits · {(_scene.Land is { } land ? $"{land.Blocks:N0} landblocks" : "no land map")}" +
                       $"{(_dirty ? " · unsaved" : "")}{(_readOnly ? " · read only" : "")}{(_world.IsLegions ? " · LEGIONS" : "")}";
        RefreshViewportHud();
    }

    private void PushUndo() { _undo.Push(JsonSerializer.Serialize(_document, CraftDocument.Json)); _redo.Clear(); }

    private void Dirty(string message) { _dirty = true; Say(message); Counts(); }

    private void Say(string text, bool error = false) { _status.Text = text; _status.Foreground = error ? Theme.Ember : Theme.Silver; }

    private void Safely(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException or FormatException or OverflowException or UnauthorizedAccessException)
        { Say(e.Message, true); }
    }

    private string NewId()
    {
        ulong id;
        do id = 0x8140FC0000000000UL | (uint)Random.Shared.Next(1, int.MaxValue);
        while (_rows.ContainsKey($"{id:X16}"));
        return $"{id:X16}";
    }

    private static bool IsNew(string id) => CraftActor.ParseId(id) >> 32 == 0x8140FC00;

    /// <summary>Validates and writes changed placements into the document (one undo step), then redraws.</summary>
    private void Commit(IReadOnlyCollection<CraftActor> actors, string message)
    {
        foreach (var a in actors)
        {
            a.Validate();
            if (_document.Editor.Extent is { } extent && !extent.Contains(a.Point.CellId))
                throw new InvalidDataException("Place the object inside this world's editable area.");
        }
        PushUndo();
        foreach (var a in actors)
        {
            _document.Actors.RemoveAll(x => x.Id.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
            _document.Actors.Add(CraftDocument.Clone(a));
        }
        RebuildRows(); _scene.RebuildMarkers(); ShowInspector(); Dirty(message);
        _audio.Cue();
    }

    // ---- selection and inspector ----------------------------------------------------------------------------------------------

    private void OnSceneSelection() { ShowInspector(); Counts(); }

    private void SelectOnly(string id, bool focus)
    {
        _scene.Selection.Clear(); _scene.Selection.Add(id);
        if (focus && Row(id) is { } a) _scene.FocusOn(a); else _scene.RebuildMarkers();
        ShowInspector();
    }

    private void ShowInspector()
    {
        _editing = _scene.Selection.Count > 0 && Row(_scene.Selection.First()) is { } a ? CraftDocument.Clone(a) : null;
        _inspector.Show(_editing, "Click a placement in the 3D view or the outliner. Ctrl+click adds to the selection; a change in the inspector then " +
                                  "applies to every selected placement (all but its place).",
                        !_readOnly && _editing is { Kind: "NPC", Enabled: true } && _scene.Selection.Count == 1 &&
                        !_scene.IsLocked(_editing.Id) ? () => Safely(EditMerchantStock) : null);
        if (_editing is not null && _scene.Selection.Count > 1) Say($"{_scene.Selection.Count} selected: changes apply to all of them (all but where each stands).");
    }

    private static readonly HashSet<string> OwnPlace = ["Id", "TemplateId", "Kind", "Cell", "X", "Y", "Z", "Heading", "Name", nameof(CraftActor.PortalDestination)];

    private void InspectorChanged(string property)
    {
        if (_editing is null) return;
        if (_scene.Selection.Any(_scene.IsLocked)) { Say("Unlock the selection to change it.", true); ShowInspector(); return; }
        var changed = new List<CraftActor> { CraftDocument.Clone(_editing) };
        if (!OwnPlace.Contains(property))
        {
            var info = typeof(CraftActor).GetProperty(property)!;
            foreach (var id in _scene.Selection.Skip(1))
                if (Row(id) is { } other) { var copy = CraftDocument.Clone(other); info.SetValue(copy, info.GetValue(_editing) is List<string> l ? l.ToList() : info.GetValue(_editing)); changed.Add(copy); }
        }
        Commit(changed, $"{property} changed on {changed.Count} placement(s). Save to apply.");
    }

    private void FocusSelected() { if (_scene.Selection.Count > 0 && Row(_scene.Selection.First()) is { } a) _scene.FocusOn(a); }

    private void EditMerchantStock()
    {
        if (_editing is not { } merchant) return;
        var path = Path.Combine(_world.Runtime, "merchant-items.json");
        if (!File.Exists(path)) throw new IOException("Read the world again with the current server build to load merchant items.");
        var catalog = JsonSerializer.Deserialize<CraftMerchantCatalog>(File.ReadAllText(path)) ??
            throw new InvalidDataException("The merchant catalog is empty.");
        var inherited = catalog.TemplateStock.GetValueOrDefault($"{CraftActor.ParseId(merchant.TemplateId):X16}") ?? [];
        if (!MerchantStockDialog.Edit(this, merchant, catalog.Items, inherited, out var offers)) return;
        var edited = CraftDocument.Clone(merchant);
        edited.MerchantStock = offers;
        Commit([edited], offers is null ? "Template stock restored. Save to apply." : $"Merchant stock set to {offers.Count} offers. Save to apply.");
    }

    private void FocusStart()
    {
        if (_document.PlayerStarts.TryGetValue("Human", out var start))
        {
            var cell = start.CellId; _scene.FocusOn((cell >> 24) * Terrain.Block + start.X, ((cell >> 16) & 255) * Terrain.Block + start.Y, start.Z); return;
        }
        _scene.FocusOn(_scene.FocusX, _scene.FocusY, _scene.GroundAt(_scene.FocusX, _scene.FocusY, _scene.FocusZ));
    }

    // ---- outliner -------------------------------------------------------------------------------------------------------------

    private string Label(CraftActor a)
    {
        var flags = new List<string>();
        if (!a.Enabled) flags.Add("removed");
        if (_hiddenIds.Contains(a.Id)) flags.Add("hidden");
        if (_lockedIds.Contains(a.Id)) flags.Add("locked");
        if (_editedIds.Contains(a.Id)) flags.Add(IsNew(a.Id) ? "new" : "edited");
        return a.Name + (flags.Count > 0 ? "  · " + string.Join(", ", flags) : "");
    }

    private TreeViewItem Item(CraftActor a)
    {
        var item = new TreeViewItem { Header = Label(a), Tag = a.Id };
        var menu = new ContextMenu();
        void M(string text, Action act) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => Safely(act); menu.Items.Add(mi); }
        M("Focus", () => SelectOnly(a.Id, focus: true));
        M("Hide / show", () => { SelectOnly(a.Id, false); Flag(_document.Editor.Hidden, !_document.Editor.Hidden.Contains(a.Id, StringComparer.OrdinalIgnoreCase), "hidden or shown"); });
        M("Lock / unlock", () => { SelectOnly(a.Id, false); Flag(_document.Editor.Locked, !_document.Editor.Locked.Contains(a.Id, StringComparer.OrdinalIgnoreCase), "locked or unlocked"); });
        M("Add to group…", () => { SelectOnly(a.Id, false); AddToGroup(); });
        if (!_readOnly && (a.Kind == "Enemy" || a.Role == CraftPlacementRole.Chest || ChestAppearance(a)))
            M("Edit loot…", () => { SelectOnly(a.Id, false); EditPlacementLoot(); });
        if (!_readOnly && a is { Kind: "Portal", Enabled: true })
            M("Change portal destination…", () => OpenPortalCreator(Row(a.Id)));
        item.ContextMenu = menu;
        return item;
    }

    private static TreeViewItem Lazy(string header, Func<IEnumerable<TreeViewItem>> children)
    {
        var node = new TreeViewItem { Header = header };
        node.Items.Add(new TreeViewItem { Header = "…" });
        var filled = false;
        node.Expanded += (_, e) =>
        {
            if (filled || e.OriginalSource != node) return; filled = true; node.Items.Clear();
            foreach (var child in children()) node.Items.Add(child);
        };
        return node;
    }

    private void RefreshTree()
    {
        _tree.Items.Clear();
        var text = _search.Text.Trim();
        if (text.Length > 0)
        {
            var found = _rows.Values.Where(a => a.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || a.Id.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                                a.Kind.Equals(text, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Name).ToList();
            var results = new TreeViewItem { Header = $"Found {found.Count:N0}{(found.Count > 500 ? " (the first 500)" : "")}", IsExpanded = true };
            foreach (var a in found.Take(500)) results.Items.Add(Item(a));
            _tree.Items.Add(results); return;
        }
        var edited = _document.Actors.Select(a => Row(a.Id)).OfType<CraftActor>().OrderBy(a => a.Name).ToList();
        _tree.Items.Add(Lazy($"Edited · {edited.Count}", () => edited.Select(Item)));
        _tree.Items.Add(Lazy($"Groups · {_document.Editor.Groups.Count}", () => _document.Editor.Groups.OrderBy(g => g.Key).Select(g =>
            Lazy($"{g.Key} · {g.Value.Count}", () => g.Value.Select(Row).OfType<CraftActor>().Select(Item)))));
        foreach (var kind in new[] { "Enemy", "NPC", "Prop", "Portal", "Lifestone", "Item" })
        {
            var all = _rows.Values.Where(a => a.Kind == kind).ToList();
            _tree.Items.Add(Lazy($"{(kind == "Enemy" ? "Enemies" : kind + "s")} · {all.Count:N0}", () => all.GroupBy(a => a.Point.CellId >> 16).OrderBy(g => g.Key)
                .Select(g => Lazy($"Landblock {g.Key:X4} · {g.Count()}", () => g.OrderBy(a => a.Name).Select(Item)))));
        }
    }

    // ---- assets, placing and prefabs ------------------------------------------------------------------------------------------

    private void FilterAssets()
    {
        var text = _assetSearch.Text.Trim();
        _assets.ItemsSource = _assetsAll.Where(a => text.Length == 0 || a.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || a.Kind.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void SetTool(Tool tool)
    {
        _scene.Tool = tool;
        RefreshViewportHud();
        if (tool != Tool.Place) { _placing = null; _placingPrefab = null; }
        if (tool != Tool.PortalDestination) _pickPortalDestination = null;
        foreach (var (t, b) in _toolButtons) { b.IsChecked = t == tool; b.Background = t == tool ? Theme.Royal : Theme.Field; }
    }

    private void StartPlacing()
    {
        if (_assets.SelectedItem is not AssetEntry asset) { Say("Choose a kind in the asset list first.", true); return; }
        if (_readOnly) { Say("Read only.", true); return; }
        _placing = asset.Template; _placingPrefab = null; SetTool(Tool.Place); _scene.Tool = Tool.Place;
        Say($"Placing {asset.Name}: click the ground in the 3D view for each one. Esc stops.");
    }

    private void StartPlacingPrefab()
    {
        if (_prefabs.SelectedItem is not CraftPrefab prefab) { Say("Choose a prefab first.", true); return; }
        _placingPrefab = prefab; _placing = null; SetTool(Tool.Place); _scene.Tool = Tool.Place;
        Say($"Placing prefab {prefab.Name} ({prefab.Parts.Count} parts): click the ground. Esc stops.");
    }

    private CraftActor NewFrom(CraftActor template, double wx, double wy, double wz, byte heading, float scale)
    {
        var a = CraftDocument.Clone(template);
        a.Id = NewId(); a.TemplateId = template.TemplateId; a.Enabled = true;
        (a.Cell, a.X, a.Y) = SceneView.CellAt(wx, wy); a.Z = (float)wz; a.Heading = heading; a.Scale = scale;
        return a;
    }

    private void PlaceAt(double x, double y, double z)
    {
        if (_readOnly) { Say("Read only.", true); return; }
        if (_placing is { } template)
        {
            var heading = _randomHeading.IsChecked == true ? (byte)Random.Shared.Next(256) : template.Heading;
            var a = NewFrom(template, x, y, z, heading, template.Scale);
            var oneShot = a.Role != CraftPlacementRole.Inherit || a.PortalDestination is not null;
            Commit([a], $"Placed {a.Name} at {a.Cell} {a.X:0.0}, {a.Y:0.0}." +
                (oneShot ? " Save to apply." : " Click again for another; Esc stops."));
            if (oneShot) SetTool(Tool.Select);
            _scene.Selection.Clear(); _scene.Selection.Add(a.Id); _scene.RebuildMarkers(); ShowInspector(); RefreshTree();
        }
        else if (_placingPrefab is { } prefab)
        {
            var placed = prefab.Parts.Select(p =>
            {
                var template2 = p.Role == CraftPlacementRole.GroundItem ? new CraftActor { TemplateId = p.TemplateId } :
                    _rows.GetValueOrDefault(p.TemplateId) ?? _catalog.FirstOrDefault(c => c.TemplateId.Equals(p.TemplateId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"Prefab part {p.Name} names a template this world does not have.");
                var px = x + p.DX; var py = y + p.DY;
                var a = NewFrom(template2, px, py, _scene.GroundAt(px, py, z) + p.DZ, p.Heading, p.Scale);
                a.Name = p.Name; a.Kind = p.Kind; a.Level = p.Level; a.Health = p.Health; a.Damage = p.Damage; a.Experience = p.Experience;
                a.Perception = p.Perception; a.Leash = p.Leash; a.RespawnSeconds = p.RespawnSeconds;
                a.PortalDestination = p.PortalDestination;
                a.MerchantStock = p.MerchantStock?.ToList();
                a.Role = p.Role;
                a.Loot = p.Loot?.ToList();
                if (p.Description is not null) a.Description = p.Description;
                if (p.Lines is not null) a.Lines = p.Lines.ToList();
                return a;
            }).ToList();
            Commit(placed, $"Placed prefab {prefab.Name}: {placed.Count} placements.");
            _scene.Selection.Clear(); foreach (var a in placed) _scene.Selection.Add(a.Id); _scene.RebuildMarkers(); RefreshTree();
        }
    }

    private List<CraftActor> SelectedRows() => _scene.Selection.Select(Row).OfType<CraftActor>().ToList();

    private void SavePrefab()
    {
        var parts = SelectedRows().Where(SceneView.Outdoor).ToList();
        if (parts.Count == 0) { Say("Select the outdoor placements to save as a prefab (Ctrl+click adds).", true); return; }
        if (Ask.Text(this, "Prefab", $"A name for these {parts.Count} placements:") is not { } name) return;
        var world = parts.Select(p => (p, SceneView.WorldOf(p))).ToList();
        double cx = world.Average(w => w.Item2.X), cy = world.Average(w => w.Item2.Y);
        var prefab = new CraftPrefab { Name = name, Parts = world.Select(w => new CraftPrefabPart
        {
            TemplateId = w.p.TemplateId, Name = w.p.Name, Kind = w.p.Kind, DX = (float)(w.Item2.X - cx), DY = (float)(w.Item2.Y - cy),
            DZ = (float)(w.p.Z - _scene.GroundAt(w.Item2.X, w.Item2.Y, w.p.Z)), Heading = w.p.Heading, Scale = w.p.Scale, Level = w.p.Level,
            Health = w.p.Health, Damage = w.p.Damage, Experience = w.p.Experience, Perception = w.p.Perception, Leash = w.p.Leash,
            RespawnSeconds = w.p.RespawnSeconds, PortalDestination = w.p.PortalDestination, MerchantStock = w.p.MerchantStock,
            Role = w.p.Role, Description = w.p.Role == CraftPlacementRole.Inherit ? null : w.p.Description,
            Lines = w.p.Role == CraftPlacementRole.Person ? w.p.Lines.ToList() : null, Loot = w.p.Loot?.ToList()
        }).ToList() };
        PushUndo(); _document.Editor.Prefabs.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); _document.Editor.Prefabs.Add(prefab);
        _document.Editor.Validate(); RefreshPrefabs(); Dirty($"Prefab {name} saved with {prefab.Parts.Count} parts.");
    }

    private void DeletePrefab()
    {
        if (_prefabs.SelectedItem is not CraftPrefab prefab) return;
        PushUndo(); _document.Editor.Prefabs.Remove(prefab); RefreshPrefabs(); Dirty($"Prefab {prefab.Name} deleted.");
    }

    private void RefreshPrefabs() { _prefabs.ItemsSource = null; _prefabs.ItemsSource = _document.Editor.Prefabs; _prefabs.DisplayMemberPath = nameof(CraftPrefab.Name); }

    // ---- spawner, clearing, groups, flags -------------------------------------------------------------------------------------

    private static int Int(TextBox box, int low, int high) =>
        int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= low && n <= high ? n
            : throw new ArgumentException($"Enter a whole number from {low} to {high}.");

    private void Spawn()
    {
        if (_readOnly) { Say("Read only.", true); return; }
        if (SelectedRows().FirstOrDefault() is not { } source || !SceneView.Outdoor(source)) { Say("Select one outdoor placement to copy.", true); return; }
        int count = Int(_spawnCount, 1, 200), radius = Int(_spawnRadius, 1, 160), vary = Int(_spawnScale, 0, 90);
        var (sx, sy) = SceneView.WorldOf(source);
        var copies = Enumerable.Range(0, count).Select(_ =>
        {
            var angle = Random.Shared.NextDouble() * Math.Tau; var distance = Math.Sqrt(Random.Shared.NextDouble()) * radius;
            double x = sx + Math.Cos(angle) * distance, y = sy + Math.Sin(angle) * distance;
            var scale = (float)Math.Clamp(source.Scale * (1 + (Random.Shared.NextDouble() * 2 - 1) * vary / 100.0), 0.1, 10);
            var a = NewFrom(source, x, y, _scene.GroundAt(x, y, source.Z), (byte)Random.Shared.Next(256), scale);
            if (_scene.Snap) { var (cell, cx, cy) = SceneView.CellAt(Math.Round(x / _scene.Grid) * _scene.Grid, Math.Round(y / _scene.Grid) * _scene.Grid); a.Cell = cell; a.X = cx; a.Y = cy; }
            return a;
        }).ToList();
        Commit(copies, $"Spawned {copies.Count} copies of {source.Name} within {radius} m."); RefreshTree();
    }

    private void ClearArea()
    {
        if (_readOnly) { Say("Read only.", true); return; }
        (double X, double Y)? centre = SelectedRows().FirstOrDefault() is { } s ? SceneView.WorldOf(s) : _scene.LastGround is { } g ? (g.X, g.Y) : null;
        if (centre is not { } c) { Say("Select a placement or click the ground first: the area is round it.", true); return; }
        var radius = Int(_clearRadius, 1, 500); var kind = (string)_clearKind.SelectedItem;
        var doomed = _rows.Values.Where(a => a.Enabled && SceneView.Outdoor(a) && (kind == "All" || a.Kind == kind) &&
            !_lockedIds.Contains(a.Id) && Math.Pow(SceneView.WorldOf(a).X - c.X, 2) + Math.Pow(SceneView.WorldOf(a).Y - c.Y, 2) <= radius * radius).ToList();
        if (doomed.Count == 0) { Say($"No {kind} within {radius} m."); return; }
        var names = string.Join(", ", doomed.GroupBy(a => a.Name).Select(g => $"{g.Count()} {g.Key}").Take(12));
        if (MessageBox.Show(this, $"Remove {doomed.Count} placement(s) within {radius} m?\n\n{names}", "Clear an area", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        Remove(doomed, $"Removed {doomed.Count} within {radius} m: {names}.");
    }

    private void Remove(List<CraftActor> actors, string message)
    {
        PushUndo();
        foreach (var a in actors)
        {
            _document.Actors.RemoveAll(x => x.Id.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
            if (!IsNew(a.Id)) { var gone = CraftDocument.Clone(a); gone.Enabled = false; _document.Actors.Add(gone); }
        }
        RebuildRows(); _scene.Selection.Clear(); _scene.RebuildMarkers(); ShowInspector(); RefreshTree(); Dirty(message);
    }

    private void RemoveSelected()
    {
        if (_readOnly) { Say("Read only.", true); return; }
        var rows = SelectedRows();
        if (rows.Any(a => _scene.IsLocked(a.Id))) { Say("Unlock the selection to remove it.", true); return; }
        if (rows.Count > 0) Remove(rows, $"Removed {rows.Count}: {string.Join(", ", rows.Select(r => r.Name).Distinct().Take(6))}. Reset brings one back.");
    }

    private void ResetSelected()
    {
        var rows = SelectedRows(); if (rows.Count == 0) return;
        PushUndo();
        foreach (var a in rows) _document.Actors.RemoveAll(x => x.Id.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
        RebuildRows(); _scene.Selection.RemoveWhere(id => !_rows.ContainsKey(id)); _scene.RebuildMarkers(); ShowInspector(); RefreshTree();
        Dirty($"{rows.Count} placement(s) back as the world has them (new ones taken out).");
    }

    private void Duplicate()
    {
        var rows = SelectedRows().Where(SceneView.Outdoor).ToList(); if (rows.Count == 0) return;
        var copies = rows.Select(a => { var (x, y) = SceneView.WorldOf(a); var c = NewFrom(a, x + 3, y, a.Z, a.Heading, a.Scale); c.Name = a.Name; return c; }).ToList();
        Commit(copies, $"Duplicated {copies.Count}, 3 m east."); _scene.Selection.Clear(); foreach (var c in copies) _scene.Selection.Add(c.Id);
        _scene.RebuildMarkers(); RefreshTree();
    }

    private void Flag(List<string> list, bool on, string what)
    {
        var ids = _scene.Selection.ToList(); if (ids.Count == 0) { Say("Select something first.", true); return; }
        PushUndo();
        foreach (var id in ids) { list.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase)); if (on) list.Add(id); }
        if (list == _document.Editor.Hidden && on) _scene.Selection.Clear();
        RebuildRows(); _scene.RebuildMarkers(); RefreshTree(); Dirty($"{ids.Count} {what}.");
    }

    private void RefreshGroups() { _groups.ItemsSource = _document.Editor.Groups.Keys.OrderBy(k => k).ToList(); if (_groups.Items.Count > 0) _groups.SelectedIndex = 0; }

    private void AddToGroup()
    {
        if (_scene.Selection.Count == 0) { Say("Select something first.", true); return; }
        if (Ask.Text(this, "Group", "The group's name (a new or an existing one):", _groups.SelectedItem as string ?? "") is not { } name) return;
        PushUndo();
        if (!_document.Editor.Groups.TryGetValue(name, out var members)) _document.Editor.Groups[name] = members = new();
        foreach (var id in _scene.Selection) if (!members.Contains(id, StringComparer.OrdinalIgnoreCase)) members.Add(id);
        _document.Editor.Validate(); RefreshGroups(); RefreshTree(); Dirty($"{_scene.Selection.Count} added to group {name}.");
    }

    private void SelectGroup()
    {
        if (_groups.SelectedItem is not string name || !_document.Editor.Groups.TryGetValue(name, out var members)) return;
        _scene.Selection.Clear(); foreach (var id in members.Where(_rows.ContainsKey)) _scene.Selection.Add(id);
        if (_scene.Selection.Count > 0 && Row(_scene.Selection.First()) is { } a) _scene.FocusOn(a);
        ShowInspector(); Say($"Group {name}: {_scene.Selection.Count} selected.");
    }

    private void DeleteGroup()
    {
        if (_groups.SelectedItem is not string name) return;
        PushUndo(); _document.Editor.Groups.Remove(name); RefreshGroups(); RefreshTree(); Dirty($"Group {name} deleted (its placements stay).");
    }

    // ---- players, starts, climate, history ------------------------------------------------------------------------------------

    private CraftPoint PlayerPoint()
    {
        if (!File.Exists(_world.Players)) throw new IOException("Start this world and enter it to use a player's position.");
        using var data = JsonDocument.Parse(File.ReadAllText(_world.Players));
        var player = data.RootElement.EnumerateArray().FirstOrDefault();
        if (player.ValueKind != JsonValueKind.Object) throw new IOException("Nobody is in this world: enter it first.");
        return player.GetProperty("Point").Deserialize<CraftPoint>()!;
    }

    private void FindPlayer()
    {
        var at = PlayerPoint(); var cell = at.CellId;
        _scene.FocusOn((cell >> 24) * Terrain.Block + at.X, ((cell >> 16) & 255) * Terrain.Block + at.Y, at.Z, 60); Say("Centred on the first player in this world.");
    }

    private void PlaceAtPlayer()
    {
        var rows = SelectedRows(); if (rows.Count != 1) { Say("Select one placement.", true); return; }
        var at = PlayerPoint(); var a = CraftDocument.Clone(rows[0]);
        a.Cell = at.Cell; a.X = at.X; a.Y = at.Y; a.Z = at.Z; a.Heading = at.Heading;
        Commit([a], $"{a.Name} moved to the player."); _scene.FocusOn(a);
    }

    private static CraftPoint Point(double wx, double wy, double wz)
    { var (cell, x, y) = SceneView.CellAt(wx, wy); return new CraftPoint { Cell = cell, X = x, Y = y, Z = (float)wz }; }

    private void SetStart(CraftPoint? point)
    {
        if (point is null) { Say("Select a placement or click the ground first.", true); return; }
        ValidateStart(point); PushUndo(); _document.PlayerStarts[(string)_species.SelectedItem] = CraftDocument.Clone(point); ShowStart(); _scene.DrawStarts();
        Dirty($"{_species.SelectedItem} start set to {point}. It applies to new characters.");
    }

    private void ValidateStart(CraftPoint point)
    {
        point.Validate();
        if (_document.Editor.Extent is { } extent && !extent.Contains(point.CellId))
            throw new InvalidDataException("Set the start inside this world's editable area.");
    }

    private void ShowStart()
    {
        _start.Show(_document.PlayerStarts.TryGetValue((string)_species.SelectedItem, out var at) ? CraftDocument.Clone(at) : null,
            "The species' own original start. Set one with the buttons above.");
        ShowStartState();
    }

    private void RefreshHistory()
    {
        _history.ItemsSource = Directory.Exists(_world.Backups)
            ? Directory.EnumerateFiles(_world.Backups, "world-craft-*.json").OrderByDescending(f => f).Take(200).Select(Path.GetFileName).ToList() : new List<string?>();
    }

    private void RestoreVersion()
    {
        if (_history.SelectedItem is not string name) { Say("Choose a version.", true); return; }
        var restored = CraftDocument.Load(Path.Combine(_world.Backups, name));
        PushUndo(); _document = restored; RefreshAll(); Dirty($"Version {name} restored into the editor. Save to put it back in the world.");
    }

    /// <summary>
    /// Climate for a Legions client (ClimateApply): saves, then writes the climate into World Craft 3's COPY of the Legions client (made on the first
    /// use, with the installed game untouched), and says how to play with it.
    /// </summary>
    private async Task ApplyClimate()
    {
        try
        {
            Save();
            if (!ClimateApply.CopyExists)
            {
                var answer = MessageBox.Show(this, "The climate is written into a COPY of the Legions client, never the installed game. World Craft 3 has not made " +
                    "its copy yet. Make it now? It copies the whole client (about 3.6 GB) to " +
                    ClimateApply.CopyFolder + " and takes a minute or two.", "Legions client copy", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (answer != MessageBoxResult.OK) { Say("No climate applied: it needs the client copy."); return; }
                var progress = new Progress<string>(text => Say(text));
                await ClimateApply.MakeCopyAsync(progress, CancellationToken.None);
            }
            Say("Applying the climate to the Legions client copy (checking the archive can take a minute)…");
            var message = await Task.Run(() => ClimateApply.Apply(ClimateApply.CopyFolder, _world.CraftFile));
            Say(message);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Say(e.Message, true); }
    }

    private void Reread()
    {
        var live = _world.IsLegions || File.Exists(_world.Players) && File.GetLastWriteTimeUtc(_world.Players) > DateTime.UtcNow.AddMinutes(-1);
        if (live && MessageBox.Show(this, "This world's server seems to be running and keeps these files itself. Read the world again anyway?", "World Craft",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        if (Prepare.Run(_world, this, force: true) is { } problem) { Say(problem, true); return; }
        LoadRuntime(); RefreshAll(); _scene.Refresh(); Say($"Read again: {_catalog.Count:N0} placements, {_scene.Land?.Blocks ?? 0:N0} landblocks.");
    }

    // ---- saving, undo ---------------------------------------------------------------------------------------------------------

    private void Save()
    {
        if (_readOnly) throw new IOException($"Read only: {_lock?.Other ?? "a picture"} is editing this world.");
        // A start under the land (a new world's start keeps the game's own height until it is moved) would put new characters inside it.
        var before = JsonSerializer.Serialize(_document, CraftDocument.Json);
        var lifted = Reground();
        if (lifted > 0) { _undo.Push(before); _redo.Clear(); ShowStart(); _scene.DrawStarts(); }
        _document.Save(_world.CraftFile); _dirty = false; RefreshHistory(); Counts();
        var gaps = StartGaps();
        Say("Saved. A running world applies placements, regions, quests and starts. Land: Land tab → Put land in the game copy." +
            (lifted > 0 ? $" {lifted} start(s) were under the land and now stand on it." : "") +
            (gaps.Count > 0 ? $" {string.Join(", ", gaps)} {(gaps.Count == 1 ? "has" : "have")} no start: press P on the land to start every race there." : ""),
            gaps.Count > 0);
    }

    /// <summary>
    /// Update world (0.5.4, your "add an update button to the server it's attached to, so the game world is live with its changes"): saves, then
    /// waits for the running world's receipt (editor-runtime\craft-applied.json, written by engines of build 162 and later) that it applied this
    /// very document, and says so; a world not running applies the edits when it starts.
    /// </summary>
    private async Task UpdateWorld()
    {
        try { Save(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Say(e.Message, true); return; }
        // A world opened from a game folder is no server's: its edits stay here until they are sent to a world (0.5.5).
        if (_world.Kind == CraftWorld.GameData)
        {
            Say("Saved in World Craft 3. No server reads a game folder's edits: Send to world… puts them into the Legions world.", true);
            return;
        }
        await WaitLive(_world, File.GetLastWriteTimeUtc(_world.CraftFile).Ticks);
    }

    /// <summary>Waits for a world's running server to say it applied the document saved at <paramref name="saved"/>, and says so.</summary>
    private async Task WaitLive(CraftWorld world, long saved)
    {
        var running = File.Exists(world.Players) && DateTime.UtcNow - File.GetLastWriteTimeUtc(world.Players) < TimeSpan.FromSeconds(8);
        if (!running)
        {
            Say($"Saved. {world.Title} is not running now: it opens with your changes when it starts (species starts apply to new characters).");
            return;
        }
        Say($"Saved: waiting for {world.Title} to put the changes live…");
        var receipt = Path.Combine(world.Runtime, "craft-applied.json");
        for (var i = 0; i < 32; i++)
        {
            await Task.Delay(250);
            try
            {
                if (!File.Exists(receipt)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(receipt));
                var root = doc.RootElement;
                if (root.GetProperty("Stamp").GetInt64() != saved) continue;
                var message = root.GetProperty("Message").GetString() ?? "";
                if (root.GetProperty("Applied").GetBoolean())
                    Say($"Live: {world.Title} applied the changes at {root.GetProperty("At").GetDateTime().ToLocalTime():HH:mm:ss}. {message}");
                else Say(message, true);
                return;
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
        }
        Say($"Saved. {world.Title} has not confirmed it (a world on a build before 162 does not): it applies saved changes within 2 seconds.");
    }

    /// <summary>
    /// Send to world (0.5.5, your "the update did not reach my server, solve it"): this world's placement edits and species starts go into another
    /// world on this PC, with that world's password asked first, its templates checked, its previous version kept, and its running server's
    /// receipt awaited.
    /// </summary>
    private async Task SendToWorld()
    {
        var quests = _document.Quests?.Count ?? 0;
        if (_document.Actors.Count == 0 && _document.PlayerStarts.Count == 0 && _document.Regions.Count == 0 && quests == 0)
        { Say("There are no placement, start, region or quest edits to send. Use Land to export terrain.", true); return; }
        var here = Path.GetFullPath(_world.CraftFile);
        var targets = CraftWorld.Discover().Where(w => !Path.GetFullPath(w.CraftFile).Equals(here, StringComparison.OrdinalIgnoreCase) && w.Kind != CraftWorld.GameData).ToList();
        if (targets.Count == 0) { Say("There is no other world on this PC to send to: start the Legions world once from AC2ModL, or create a project.", true); return; }
        var target = WorldList.Pick(this, targets, "Send to world",
            $"Choose the world to receive {_document.Actors.Count} placements, {_document.PlayerStarts.Count} starts, {_document.Regions.Count} regions and {quests} quests from {_world.Title}.");
        if (target is null || !Access.Unlock(target, this)) return;
        var missing = CraftMerge.MissingTemplates(_document, target.Catalog);
        if (missing.Count > 0) { Say($"{target.Title} does not have {string.Join(", ", missing.Take(4))}: nothing was sent.", true); return; }
        try
        {
            using var targetLock = new EditLock(target.CraftFile);
            if (!targetLock.Held) { Say($"{targetLock.Other} is editing {target.Title}: nothing was sent.", true); return; }
            var doc = CraftDocument.Load(target.CraftFile);
            var (added, replaced, starts, regions) = CraftMerge.Into(_document, doc);
            doc.Save(target.CraftFile);
            Say($"Sent {added} new placements, {replaced} replacements, {starts} starts, {regions} regions and {quests} quests to {target.Title}.");
            await WaitLive(target, File.GetLastWriteTimeUtc(target.CraftFile).Ticks);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { Say($"Not sent: {e.Message}", true); }
    }

    /// <summary>
    /// Save to AC2Worlds (10 December 2026, your "let it work to save the world to load into Server Tool Legions"): the world as it is in the editor,
    /// saved or not, goes to Desktop\AC2Worlds\NAME (SavedWorlds), where the Legions Server Tool finds it. This world's own file is not touched.
    /// </summary>
    private void SaveToWorlds()
    {
        if (StartGaps() is { Count: > 0 } gaps && MessageBox.Show(this,
                $"{string.Join(", ", gaps)} {(gaps.Count == 1 ? "has" : "have")} no start in this world, so {(gaps.Count == 1 ? "that race begins" : "those races begin")} " +
                "at the game's own start (Arwic), not on your land.\n\nCancel, then press P on the land to start every race there; or OK to save it as it is.",
                "Save to AC2Worlds", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var before = JsonSerializer.Serialize(_document, CraftDocument.Json);
        if (Reground() > 0) { _undo.Push(before); _redo.Clear(); _dirty = true; ShowStart(); _scene.DrawStarts(); }
        var saved = SavedWorlds.List();
        if (SavedWorldsDialog.AskSave(this, _savedAs ?? _world.Title, saved) is not { } choice) return;
        var folder = SavedWorlds.FolderFor(choice.Name);
        if (saved.FirstOrDefault(w => Path.GetFullPath(w.Folder).Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)) is { } existing &&
            !string.Equals(existing.Name, _savedAs, StringComparison.OrdinalIgnoreCase) &&
            MessageBox.Show(this, $"{existing.Name} is already in AC2Worlds (saved {existing.SavedAt.ToLocalTime():d MMM yyyy HH:mm}). Replace it with this world?",
                "Save to AC2Worlds", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        folder = SavedWorlds.Save(_document, choice.Name, _world.Title, choice.Note);
        _savedAs = choice.Name;
        Say($"Saved to {folder}: {_document.Actors.Count} placements, {_document.PlayerStarts.Count} starts. " +
            "In the Legions Server Tool: NEW WORLD… → A World Craft 3 world, or LOAD WORLD… for a world it hosts.");
    }

    /// <summary>Load from AC2Worlds: a saved world's document in place of the editor's (undoable); Save then puts it in this world.</summary>
    private void LoadFromWorlds()
    {
        if (_readOnly) throw new IOException($"Read only: {_lock?.Other ?? "a picture"} is editing this world.");
        var saved = SavedWorlds.List();
        if (saved.Count == 0) { Say($"No world is saved in {SavedWorlds.Root} yet: Save to AC2Worlds… makes one.", true); return; }
        if (SavedWorldsDialog.Pick(this, saved, $"Choose the world to bring into the editor in place of {_world.Title}'s edits. Undo takes it back; " +
                                                $"Save puts it in {_world.Title}.") is not { } pick) return;
        var document = CraftDocument.Load(pick.CraftFile);
        var missing = CraftMerge.MissingTemplates(document, _world.Catalog);
        if (missing.Count > 0) { Say($"{_world.Title} does not have {string.Join(", ", missing.Take(4))}: {pick.Name} was not loaded.", true); return; }
        PushUndo(); _document = document; _savedAs = pick.Name; RefreshAll();
        Dirty($"{pick.Name} loaded from AC2Worlds ({document.Actors.Count} placements, {document.PlayerStarts.Count} starts). Save to put it in {_world.Title}.");
    }

    private void Undo()
    {
        if (!_undo.TryPop(out var previous)) return;
        _redo.Push(JsonSerializer.Serialize(_document, CraftDocument.Json));
        _document = JsonSerializer.Deserialize<CraftDocument>(previous)!; RefreshAll(); Dirty("Undone.");
    }

    private void Redo()
    {
        if (!_redo.TryPop(out var next)) return;
        _undo.Push(JsonSerializer.Serialize(_document, CraftDocument.Json));
        _document = JsonSerializer.Deserialize<CraftDocument>(next)!; RefreshAll(); Dirty("Redone.");
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.S when ctrl: Safely(Save); break;
            case Key.U when ctrl: _ = UpdateWorld(); break;
            case Key.Z when ctrl: Undo(); break;
            case Key.Y when ctrl: Redo(); break;
            case Key.D when ctrl: Safely(Duplicate); break;
            case Key.Delete: Safely(RemoveSelected); break;
            case Key.Escape: SetTool(Tool.Select); Say("Placing stopped."); break;
            case Key.D1: SetTool(Tool.Select); break;
            case Key.D2: SetTool(Tool.Move); break;
            case Key.D3: SetTool(Tool.Rotate); break;
            case Key.D4: SetTool(Tool.Scale); break;
            case Key.P when !ctrl: PlayerStartKey(); break;
            case Key.O when !ctrl: ToggleAllOutlines(); break;
            case Key.A when ctrl: SelectShown(null); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Draws the window into a picture without showing it on the desktop (the tests' --snapshot), then closes.</summary>
    public void Snapshot(string png, string? tab = null, bool top = false, bool layers = false, string? view = null, string? outline = null, bool select = false)
    {
        _snapshotting = true;
        _scene.ShowGrid = _scene.ShowDensity = layers;
        WindowStartupLocation = WindowStartupLocation.Manual; Left = -32000; Top = -32000; ShowActivated = false; ShowInTaskbar = false;
        Show();
        if (view is not null)
        {
            var p = view.Split(',');
            if (p.Length != 4 || !ushort.TryParse(p[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var block) ||
                !double.TryParse(p[1], CultureInfo.InvariantCulture, out var x) || !double.TryParse(p[2], CultureInfo.InvariantCulture, out var y) ||
                !double.TryParse(p[3], CultureInfo.InvariantCulture, out var distance) || x is < 0 or >= 160 || y is < 0 or >= 160 || distance is < 5 or > 900)
                throw new ArgumentException("Snapshot view expects landblock,x,y,distance.");
            var wx = (block >> 8) * Terrain.Block + x;
            var wy = (block & 255) * Terrain.Block + y;
            _scene.FocusOn(wx, wy, _scene.GroundAt(wx, wy, 0), distance);
        }
        else if (_rows.Values.FirstOrDefault(a => a.Kind == "NPC" && SceneView.Outdoor(a) && _scene.Land?.Ground(SceneView.WorldOf(a).X, SceneView.WorldOf(a).Y) is not null) is { } npc)
        { _scene.Selection.Add(npc.Id); _scene.FocusOn(npc); ShowInspector(); }
        if (tab is not null)
            foreach (var tabs in new[] { _leftTabs, _rightTabs })
                foreach (TabItem item in tabs.Items)
                    if (string.Equals(item.Header as string, tab, StringComparison.OrdinalIgnoreCase)) tabs.SelectedItem = item;
        if (top) { _scene.Distance = 400; _scene.ToggleTop(); }
        UpdateLayout(); _scene.Settle();
        if (outline is not null)
        {
            // --outline all, or kinds such as Enemy,NPC: the Show strip's outlines (and with --select, its Select them).
            var kinds = outline.Equals("all", StringComparison.OrdinalIgnoreCase) ? SceneView.OutlineKinds.Select(k => k.Kind)
                : outline.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(w => SceneView.OutlineKinds.FirstOrDefault(k => k.Kind.Equals(w, StringComparison.OrdinalIgnoreCase) || k.Label.Equals(w, StringComparison.OrdinalIgnoreCase)).Kind ??
                                 throw new ArgumentException($"--outline: no kind {w} (all, or {string.Join(", ", SceneView.OutlineKinds.Select(k => k.Label))})."));
            SetOutlined(kinds);
            if (select) SelectShown(null);
            UpdateLayout();
            Console.WriteLine($"Show: {_scene.OutlinedCount} placements outlined ({string.Join(", ", SceneView.OutlineKinds.Select(k => $"{k.Label} {_scene.CountInView().GetValueOrDefault(k.Kind)}"))} in view); " +
                              $"{_scene.Selection.Count} selected. {_status.Text}");
        }
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)Content;
        var bitmap = new RenderTargetBitmap((int)Math.Max(1, content.ActualWidth), (int)Math.Max(1, content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(png)) encoder.Save(file);
        Console.WriteLine($"Preview: {_scene.RenderedModels} game models, {_scene.TexturedParts} textured parts.");
        Console.WriteLine($"Landscape: {_scene.TexturedLandblocks} textured landblocks, {_scene.RenderedScenery} archived scenery objects, {_scene.GrassTufts} grass tufts.");
        Console.WriteLine($"Audio: {(EditorAudio.ReadNativeWave(_scene.Models, 0x0C000001) is { Length: > 44 } ? "game wave readable" : "game wave unavailable")}.");
        Close();
    }
}
