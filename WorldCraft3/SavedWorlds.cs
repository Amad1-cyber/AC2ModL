using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// A world saved in AC2Worlds (10 December 2026, your "let it work to save the world to load into Server Tool Legions", in
/// Desktop\AC2Worlds): one folder per world, named after it, holding its World Craft document (world-craft.json: placements, species
/// starts, regions, quests, climate, terrain drafts) and world.json, which says what it is. The Legions Server Tool lists these folders:
/// NEW WORLD… starts a hosted world from one, LOAD WORLD… puts one into a world it hosts. World Craft 3 can bring one back into the
/// editor (Load from AC2Worlds…). The folder holds no game data, so it stays small enough to keep on a synced desktop.
/// </summary>
internal sealed record SavedWorld(string Name, string Folder, DateTime SavedAt, string From, int Placements, int Starts, int Regions, int Quests, string Note)
{
    public string CraftFile => Path.Combine(Folder, SavedWorlds.CraftFileName);
    public override string ToString() =>
        $"{Name}  ·  saved {SavedAt.ToLocalTime():d MMM yyyy HH:mm}  ·  {Placements} placements, {Starts} starts, {Regions} regions, {Quests} quests";
}

internal static class SavedWorlds
{
    public const string CraftFileName = "world-craft.json", InfoFileName = "world.json";
    /// <summary>The manifest's format: the Legions Server Tool reads the same file.</summary>
    public const int Format = 1;

    /// <summary>Desktop\AC2Worlds (on this PC C:\Users\…\OneDrive\Desktop\AC2Worlds); AC2WORLDS in the environment points elsewhere.</summary>
    public static string Root =>
        Environment.GetEnvironmentVariable("AC2WORLDS") is { Length: > 0 } custom ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AC2Worlds");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    /// <summary>What world.json says (camelCase), written beside the document.</summary>
    internal sealed class Info
    {
        public int Format { get; set; } = SavedWorlds.Format;
        public string Name { get; set; } = "";
        public string Game { get; set; } = AppInfo.Game;
        public DateTime SavedAt { get; set; }
        public string SavedBy { get; set; } = "";
        public string From { get; set; } = "";
        public int Placements { get; set; }
        public List<string> Starts { get; set; } = new();
        public int Regions { get; set; }
        public int Quests { get; set; }
        public int TerrainEdits { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Note { get; set; } = "";
    }

    /// <summary>A folder name for a world's name: the letters Windows allows, trimmed; null when nothing usable is left.</summary>
    public static string? FolderName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Trim().Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (clean.Length > 64) clean = clean[..64].Trim().TrimEnd('.');
        if (clean.Length == 0 || clean.All(c => c == '.')) return null;
        // Names Windows keeps for devices (CON, NUL, COM1…) cannot be folders.
        var stem = clean.Split('.')[0].Trim().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])
            ? "World " + clean : clean;
    }

    public static string FolderFor(string name) =>
        Path.Combine(Root, FolderName(name) ?? throw new InvalidDataException("Give the world a name of letters, digits or spaces."));

    /// <summary>The worlds saved in AC2Worlds, the newest first (a folder with a world-craft.json; world.json when it has one).</summary>
    public static List<SavedWorld> List(string? root = null)
    {
        root ??= Root;
        var found = new List<SavedWorld>();
        if (!Directory.Exists(root)) return found;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var craft = Path.Combine(folder, CraftFileName);
            if (!File.Exists(craft)) continue;
            Info? info = null;
            try { if (File.Exists(Path.Combine(folder, InfoFileName))) info = JsonSerializer.Deserialize<Info>(File.ReadAllText(Path.Combine(folder, InfoFileName)), Json); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            found.Add(new SavedWorld(info?.Name is { Length: > 0 } n ? n : Path.GetFileName(folder), folder,
                info?.SavedAt is { } at && at > DateTime.MinValue ? at : File.GetLastWriteTimeUtc(craft),
                info?.From ?? "", info?.Placements ?? 0, info?.Starts.Count ?? 0, info?.Regions ?? 0, info?.Quests ?? 0, info?.Note ?? ""));
        }
        return found.OrderByDescending(w => w.SavedAt).ToList();
    }

    /// <summary>
    /// Saves a document as the world <paramref name="name"/> in AC2Worlds (a saved world of that name is replaced), with its world.json.
    /// The document is checked and written the way World Craft saves a world, but no version history is kept in AC2Worlds. The world's folder.
    /// </summary>
    public static string Save(CraftDocument document, string name, string from, string note = "", string? root = null)
    {
        var folderName = FolderName(name) ?? throw new InvalidDataException("Give the world a name of letters, digits or spaces.");
        var folder = Path.Combine(root ?? Root, folderName);
        var copy = CraftDocument.Clone(document);
        // CraftDocument.Save checks the document, sets its schema and writes it whole; written in a scratch folder first, so AC2Worlds gets
        // no craft-backups folder and a half-written file never replaces a good one.
        var scratch = Path.Combine(Path.GetTempPath(), "WorldCraft3-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            var written = Path.Combine(scratch, CraftFileName);
            copy.Save(written);
            Directory.CreateDirectory(folder);
            File.Copy(written, Path.Combine(folder, CraftFileName), overwrite: true);
        }
        finally { try { Directory.Delete(scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        var info = new Info
        {
            Name = name.Trim(), SavedAt = DateTime.UtcNow, SavedBy = $"{AppInfo.Name} {AppInfo.Version}".Trim(), From = from,
            Placements = copy.Actors.Count, Starts = copy.PlayerStarts.Keys.OrderBy(k => Array.IndexOf(CraftWorld.Species, k)).ToList(),
            Regions = copy.Regions.Count, Quests = copy.Quests?.Count ?? 0, TerrainEdits = copy.Land?.Count ?? 0, Note = note.Trim(),
        };
        File.WriteAllText(Path.Combine(folder, InfoFileName), JsonSerializer.Serialize(info, Json));
        return folder;
    }
}

/// <summary>The two AC2Worlds dialogs: the name to save under (with the worlds already there), and choosing a saved world to load.</summary>
internal static class SavedWorldsDialog
{
    public static (string Name, string Note)? AskSave(Window owner, string initialName, List<SavedWorld> saved)
    {
        var window = new Window { Title = "Save to AC2Worlds", Width = 560, Height = 460, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var dock = new DockPanel { Margin = new Thickness(16) };
        var head = new StackPanel(); DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
        head.Children.Add(Theme.Note($"The world as it is in the editor is saved in {SavedWorlds.Root}, in a folder of its name. The Legions Server Tool " +
                                     "hosts it: NEW WORLD… → A World Craft 3 world, or LOAD WORLD… for a world it already hosts."));
        head.Children.Add(Theme.Note("Its name"));
        var name = new TextBox { Text = initialName, Margin = new Thickness(4), MaxLength = 64 }; head.Children.Add(name);
        head.Children.Add(Theme.Note("A note for whoever hosts it (optional)"));
        var note = new TextBox { Margin = new Thickness(4), MaxLength = 300 }; head.Children.Add(note);
        head.Children.Add(Theme.Note(saved.Count == 0 ? "No world is saved there yet." : "Saved there already (choose one to replace it):"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); dock.Children.Add(buttons);
        var list = new ListBox { ItemsSource = saved, Margin = new Thickness(0, 2, 0, 0) };
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is SavedWorld w) { name.Text = w.Name; note.Text = w.Note; } };
        dock.Children.Add(list);
        var open = new Button { Content = "Open the folder", MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
        open.Click += (_, _) =>
        {
            Directory.CreateDirectory(SavedWorlds.Root);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{SavedWorlds.Root}\"") { UseShellExecute = true })?.Dispose();
        };
        buttons.Children.Add(open);
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 100 };
        save.Click += (_, _) =>
        {
            if (SavedWorlds.FolderName(name.Text) is null) { MessageBox.Show(window, "Give the world a name of letters, digits or spaces.", "Save to AC2Worlds"); return; }
            window.DialogResult = true;
        };
        buttons.Children.Add(save);
        window.Content = dock;
        window.Loaded += (_, _) => { Keyboard.Focus(name); name.SelectAll(); };
        return window.ShowDialog() == true ? (name.Text.Trim(), note.Text.Trim()) : null;
    }

    public static SavedWorld? Pick(Window owner, List<SavedWorld> saved, string note)
    {
        var window = new Window { Title = "Load from AC2Worlds", Width = 560, Height = 380, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var dock = new DockPanel { Margin = new Thickness(16) };
        var head = Theme.Note(note); DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); dock.Children.Add(buttons);
        var list = new ListBox { ItemsSource = saved, Margin = new Thickness(0, 6, 0, 0) };
        if (saved.Count > 0) list.SelectedIndex = 0;
        dock.Children.Add(list);
        SavedWorld? chosen = null;
        void Done() { if (list.SelectedItem is SavedWorld w) { chosen = w; window.DialogResult = true; } }
        list.MouseDoubleClick += (_, _) => Done();
        var load = new Button { Content = "Load", IsDefault = true, MinWidth = 100 }; load.Click += (_, _) => Done();
        buttons.Children.Add(load);
        window.Content = dock;
        return window.ShowDialog() == true ? chosen : null;
    }
}
