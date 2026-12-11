using System.Windows;
using Microsoft.Win32;

namespace LegionsServerTool;

/// <summary>
/// A new world: its name, where it starts from (the Legions world as it comes, or a World Craft 3 world: its world-craft.json is copied in,
/// so its places, creatures, weather and species start points are the new world's from the first start; 10 December 2026, your
/// "world craft 3 world set to the start"), and the Legions world data it runs on.
/// </summary>
public partial class NewWorldDialog : Window
{
    internal ServerProfile? Created { get; private set; }
    internal string? FromWorldCraft { get; private set; }
    private string _autoName = "My Legions world"; // the name the dialog filled in itself (a saved world's), replaced when another is chosen

    public NewWorldDialog()
    {
        InitializeComponent();
        DatsBox.Text = Engine.Ac2ModLWorldData() ?? "";
        NameBox.Text = _autoName;
        // The worlds World Craft 3 saved in AC2Worlds, the newest chosen: starting from one is what saving it there was for.
        var saved = SavedWorlds.List();
        SavedList.ItemsSource = saved;
        SavedList.Visibility = saved.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SavedNote.Text = saved.Count > 0 ? $"Saved by World Craft 3 in {SavedWorlds.Root}:"
            : $"World Craft 3's Save to AC2Worlds… puts worlds in {SavedWorlds.Root}; they appear here. Or choose a world-craft.json:";
        if (saved.Count > 0) SavedList.SelectedIndex = 0;
        else CraftBox.Text = Engine.Ac2ModLWorldCraft() ?? "";
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void OnSavedChosen(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (SavedList.SelectedItem is not SavedWorld world) return;
        CraftBox.Text = world.CraftFile;
        CraftStart.IsChecked = true;
        if (NameBox.Text.Trim() == _autoName) NameBox.Text = _autoName = world.Name.Length > 32 ? world.Name[..32].Trim() : world.Name;
    }

    private void OnChooseCraft(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "A World Craft 3 world's world-craft.json", Filter = "World Craft worlds (world-craft.json)|world-craft.json|JSON files (*.json)|*.json" };
        if (CraftBox.Text.Length > 0 && Path.GetDirectoryName(CraftBox.Text) is { } folder && Directory.Exists(folder)) dialog.InitialDirectory = folder;
        else if (Directory.Exists(SavedWorlds.Root)) dialog.InitialDirectory = SavedWorlds.Root;
        if (dialog.ShowDialog(this) == true) { CraftBox.Text = dialog.FileName; CraftStart.IsChecked = true; SavedList.SelectedIndex = -1; }
    }

    private void OnChooseDats(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "The Legions world data (the folder with portal.dat and cell_1.dat)" };
        if (Directory.Exists(DatsBox.Text)) dialog.InitialDirectory = DatsBox.Text;
        if (dialog.ShowDialog(this) == true) DatsBox.Text = dialog.FolderName;
    }

    private void OnMake(object sender, RoutedEventArgs e)
    {
        void Fail(string text) { ErrorText.Text = text; ErrorText.Visibility = Visibility.Visible; }
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { Fail("Give the world a name."); return; }
        var dats = DatsBox.Text.Trim();
        if (!Engine.LooksLikeWorldData(dats)) { Fail("That folder has no portal.dat and cell_1.dat. Choose the Legions world data AC2ModL prepared (Settings, Legions world data)."); return; }
        var craft = CraftStart.IsChecked == true ? CraftBox.Text.Trim() : "";
        if (CraftStart.IsChecked == true && craft.Length == 0) { Fail("Choose a World Craft 3 world, or start from the Legions world as it comes."); return; }
        if (craft.Length > 0 && SavedWorlds.Problem(craft) is { } notCraft) { Fail(notCraft + " Choose a World Craft 3 world, or start from the Legions world as it comes."); return; }

        var folder = ProfileStore.NewFolder(name);
        var source = craft.Length > 0 ? SavedWorlds.NameOf(craft) : "";
        try
        {
            Directory.CreateDirectory(folder);
            new WorldRules().Save(Path.Combine(folder, "rules.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("The world's folder could not be made: " + ex.Message); return; }

        // Ports that no other world of the tool uses (each world its own, ten apart).
        var taken = ProfileStore.Load();
        var offset = 0;
        while (taken.Any(p => p.WorldPort == 9500 + offset || p.BridgePort == 9590 + offset || p.PlayersPort == 9450 + offset)) offset += 2;
        Created = new ServerProfile
        {
            Name = name, Folder = folder, Dats = dats, Code = ServerProfile.NewCode(), Reach = Reach.Lan,
            WorldPort = 9500 + offset, BridgePort = 9590 + offset, PlayersPort = 9450 + offset,
            LanAddress = Network.LanAddresses().FirstOrDefault().Address ?? "",
            WorldCraftSource = source,
        };
        try { if (craft.Length > 0) SavedWorlds.LoadInto(Created, craft); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Created = null; Fail("The World Craft 3 world could not be copied in: " + ex.Message); return; }
        FromWorldCraft = craft.Length > 0 ? source : null;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
