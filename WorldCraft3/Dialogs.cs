using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WorldCraft3;

/// <summary>Which world to edit: the Legions world the AC2ModL launcher hosts on this PC, a project World Craft made, a Legions game folder, or any folder.</summary>
internal static class WorldPicker
{
    public static CraftWorld? Choose() => Choose(out _);

    public static CraftWorld? Choose(out bool viewOnly)
    {
        var worlds = CraftWorld.Discover();
        var window = new Window { Title = $"MOD-AC2 World Craft 3 {AppInfo.Label}", Width = 600, Height = 530, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var dock = new DockPanel { Margin = new Thickness(16) };
        var head = new StackPanel();
        head.Children.Add(new TextBlock { Text = "MOD-AC2 World Craft 3", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Theme.Silver });
        head.Children.Add(Theme.Note("The 3D world editor for Asheron's Call 2: Legions. Choose the world to edit. Its server writes the land and " +
            "the placements the editor shows when it starts (World Craft reads them from the game data itself the first time), so the Legions world opens even before it has run."));
        DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); dock.Children.Add(buttons);
        var list = new ListBox { ItemsSource = worlds, DisplayMemberPath = null, Margin = new Thickness(0, 6, 0, 0) };
        list.ItemTemplate = null;
        dock.Children.Add(list);
        CraftWorld? chosen = null;
        var chosenViewOnly = false;
        void Open() { if (list.SelectedItem is CraftWorld w) { chosen = w; chosenViewOnly = false; window.DialogResult = true; } }
        var legionsCard = LegionsLink.BuildCard(window, preview =>
        {
            chosen = preview;
            chosenViewOnly = false;
            window.DialogResult = true;
        }, out var refreshLegions);
        head.Children.Add(legionsCard);
        list.MouseDoubleClick += (_, _) => Open();
        buttons.Children.Add(Theme.Button("New world…", (_, _) =>
        {
            if (NewWorldDialog.Create(window) is not { } created) return;
            chosen = created;
            window.DialogResult = true;
        }));
        buttons.Children.Add(Theme.Button("Open folder…", (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "A Legions world folder, a server folder or a Legions game folder" };
            if (dialog.ShowDialog(window) != true) return;
            try { chosen = CraftWorld.FromFolder(dialog.FolderName); window.DialogResult = true; }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            { MessageBox.Show(window, e.Message, "World Craft 3"); }
        }));
        window.Loaded += (_, _) => refreshLegions();
        buttons.Children.Add(new Button { Content = "Edit world", IsDefault = true, MinWidth = 100 });
        ((Button)buttons.Children[^1]).Click += (_, _) => Open();
        if (worlds.Count > 0) list.SelectedIndex = 0;
        else head.Children.Add(Theme.Note("Create a world or open its folder to get started."));
        window.Content = dock;
        var accepted = window.ShowDialog() == true;
        viewOnly = accepted && chosenViewOnly;
        return accepted ? chosen : null;
    }
}

internal static class NewWorldDialog
{
    public static CraftWorld? Create(Window owner, string? gameFolder = null)
    {
        var window = new Window { Title = "Create world", Width = 500, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(18) };
        var games = CraftWorld.GameSources(gameFolder);
        var source = new ComboBox { ItemsSource = games, SelectedIndex = games.Count > 0 ? 0 : -1, Margin = new Thickness(4) };
        panel.Children.Add(Theme.Note("Legions game data"));
        panel.Children.Add(source);
        panel.Children.Add(Theme.Button("Choose game folder…", (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the Legions game folder (with portal.dat and cell_1.dat)" };
            if (pick.ShowDialog(window) != true || !CraftWorld.IsGameFolder(pick.FolderName)) return;
            var chosen = new CraftWorld.GameSource(Path.GetFileName(pick.FolderName), pick.FolderName);
            source.ItemsSource = null; games.Add(chosen); source.ItemsSource = games; source.SelectedItem = chosen;
        }));
        TextBox Field(Panel parent, string label, string value, double width = double.NaN)
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            column.Children.Add(Theme.Note(label));
            var box = new TextBox { Text = value, MinWidth = width, Margin = new Thickness(4) };
            column.Children.Add(box); parent.Children.Add(column); return box;
        }
        var title = Field(panel, "World name", "New world", 420);
        title.MaxLength = 64;
        panel.Children.Add(Theme.Heading("Editable area"));
        var size = new WrapPanel(); panel.Children.Add(size);
        var width = Field(size, "Width (landblocks)", "5", 145);
        var height = Field(size, "Height (landblocks)", "5", 145);
        panel.Children.Add(Theme.Note("Each landblock is 160 m. The editable area is centred on the starting landblock."));
        panel.Children.Add(Theme.Heading("Player start"));
        var start = new WrapPanel(); panel.Children.Add(start);
        var block = Field(start, "Landblock (hex)", "75B9", 120);
        var east = Field(start, "X (metres east)", "135", 106);
        var north = Field(start, "Y (metres north)", "15", 106);
        panel.Children.Add(Theme.Note("The start uses the ground height from the chosen game. You can move it for each species in Starts."));
        var problem = new TextBlock { Foreground = Theme.Ember, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        panel.Children.Add(problem);
        CraftWorld? world = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var create = new Button { Content = "Create world", IsDefault = true };
        buttons.Children.Add(create); panel.Children.Add(buttons);
        create.Click += (_, _) =>
        {
            if (source.SelectedItem is not CraftWorld.GameSource selected)
            { problem.Text = "Choose a Legions game folder."; return; }
            if (!int.TryParse(width.Text, out var w) || !int.TryParse(height.Text, out var h) ||
                !int.TryParse(block.Text.Trim(), System.Globalization.NumberStyles.HexNumber, null, out var landblock) ||
                !double.TryParse(east.Text, out var x) || !double.TryParse(north.Text, out var y))
            { problem.Text = "Check the world size and start coordinates."; return; }
            try { world = CraftWorld.CreateProject(title.Text, selected.Folder, w, h, landblock, x, y); window.DialogResult = true; }
            catch (Exception ex) when (NativeModels.CanSkip(ex)) { problem.Text = ex.Message; }
        };
        window.Content = panel;
        window.Loaded += (_, _) => { title.Focus(); title.SelectAll(); };
        return window.ShowDialog() == true ? world : null;
    }
}

/// <summary>Choosing one of the other worlds on this PC (Send to world).</summary>
internal static class WorldList
{
    public static CraftWorld? Pick(Window owner, List<CraftWorld> worlds, string title, string note)
    {
        var window = new Window { Title = title, Width = 520, Height = 380, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var dock = new DockPanel { Margin = new Thickness(16) };
        var head = Theme.Note(note); DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); dock.Children.Add(buttons);
        var list = new ListBox { ItemsSource = worlds, Margin = new Thickness(0, 6, 0, 0) };
        if (worlds.Count > 0) list.SelectedIndex = 0;
        dock.Children.Add(list);
        CraftWorld? chosen = null;
        void Done() { if (list.SelectedItem is CraftWorld w) { chosen = w; window.DialogResult = true; } }
        list.MouseDoubleClick += (_, _) => Done();
        var send = new Button { Content = "Send", IsDefault = true, MinWidth = 100 }; send.Click += (_, _) => Done();
        buttons.Children.Add(send);
        window.Content = dock;
        return window.ShowDialog() == true ? chosen : null;
    }
}

/// <summary>A one-line question (a group's or prefab's name, a count).</summary>
internal static class Ask
{
    public static string? Text(Window owner, string title, string question, string initial = "")
    {
        var window = new Window { Title = title, Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(Theme.Note(question));
        var box = new TextBox { Text = initial, Margin = new Thickness(4) }; panel.Children.Add(box);
        var ok = new Button { Content = "OK", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80 };
        ok.Click += (_, _) => window.DialogResult = true; panel.Children.Add(ok);
        window.Content = panel; window.Loaded += (_, _) => { Keyboard.Focus(box); box.SelectAll(); };
        return window.ShowDialog() == true && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}
