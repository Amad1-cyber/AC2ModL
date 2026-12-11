using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace LegionsServerTool;

/// <summary>
/// LOAD WORLD… (10 December 2026, your "let it work to save the world to load into Server Tool Legions"): a World Craft 3 world saved in
/// AC2Worlds (or any world-craft.json) chosen for a world the tool hosts. MainWindow puts it in (SavedWorlds.LoadInto).
/// </summary>
public partial class LoadWorldDialog : Window
{
    /// <summary>The world-craft.json chosen.</summary>
    internal string? Chosen { get; private set; }

    internal LoadWorldDialog(ServerProfile world, bool running)
    {
        InitializeComponent();
        ForWorld.Text = $"INTO {world.Name.ToUpperInvariant()}" + (world.WorldCraftSource.Length > 0 ? $"  ·  NOW: {world.WorldCraftSource.ToUpperInvariant()}" : "");
        var saved = SavedWorlds.List();
        SavedList.ItemsSource = saved;
        SavedNote.Text = saved.Count > 0 ? $"Saved by World Craft 3 in {SavedWorlds.Root}:"
            : $"No world is saved in {SavedWorlds.Root} yet: World Craft 3's Save to AC2Worlds… puts them there. Or choose a world-craft.json:";
        SavedList.Visibility = saved.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (saved.Count > 0) SavedList.SelectedIndex = 0;
        LoadNote.Text = "It takes the place of this world's World Craft edits (placements, creatures, species starts, regions, quests); the ones it has now are kept " +
                        "in its craft-backups folder. Characters, accounts and rules stay as they are. " +
                        (running ? "The world is running: it puts the new one live within 2 seconds; species starts apply to new characters."
                                 : "It applies when the world starts.");
    }

    private void OnSavedChosen(object sender, SelectionChangedEventArgs e)
    {
        if (SavedList.SelectedItem is SavedWorld world) CraftBox.Text = world.CraftFile;
    }

    private void OnChooseCraft(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "A World Craft 3 world's world-craft.json", Filter = "World Craft worlds (world-craft.json)|world-craft.json|JSON files (*.json)|*.json" };
        if (CraftBox.Text.Length > 0 && Path.GetDirectoryName(CraftBox.Text) is { } folder && Directory.Exists(folder)) dialog.InitialDirectory = folder;
        else if (Directory.Exists(SavedWorlds.Root)) dialog.InitialDirectory = SavedWorlds.Root;
        if (dialog.ShowDialog(this) == true) { CraftBox.Text = dialog.FileName; SavedList.SelectedIndex = -1; }
    }

    private void OnLoad(object sender, RoutedEventArgs e)
    {
        var craft = CraftBox.Text.Trim();
        var problem = craft.Length == 0 ? "Choose a World Craft 3 world." : SavedWorlds.Problem(craft);
        if (problem is not null) { ErrorText.Text = problem; ErrorText.Visibility = Visibility.Visible; return; }
        Chosen = craft;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
