using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal sealed partial class MainWindow
{
    private enum LandBrush { Raise, Lower, Level, Smooth, Paint, Restore }
    private sealed record LandMaterial(byte Type, uint Texture, ImageSource Picture)
    {
        public override string ToString() => $"Terrain {Type} · {Texture:X8}";
    }

    private readonly ComboBox _landMaterial = new();
    private readonly TextBlock _plays = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Dim, Margin = new Thickness(4, 4, 4, 2) };
    private void ShowPlays() => _plays.Text = $"AC2ModL plays: {(LauncherSettings.Plays(ClimateApply.CopyFolder) ? "World Craft 3's game copy" : LauncherSettings.GameFolder())}";
    private readonly Image _landSwatch = new() { Width = 76, Height = 76, Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };

    private UIElement LandPanel()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Theme.Note("Click a point in the viewport to centre the brush or generate terrain around its landblock."));
        var brush = new ComboBox { ItemsSource = Enum.GetValues<LandBrush>(), SelectedIndex = 0 };
        var radius = AuthorField("30", 5);
        var metres = AuthorField("8", 8);
        panel.Children.Add(Row("Brush", brush));
        panel.Children.Add(Row("Radius (m)", radius));
        panel.Children.Add(Row("Height change (m)", metres));
        panel.Children.Add(Row("Texture", _landMaterial));
        panel.Children.Add(_landSwatch);
        _landMaterial.SelectionChanged += (_, _) => _landSwatch.Source = (_landMaterial.SelectedItem as LandMaterial)?.Picture;
        var apply = Theme.Button("Apply brush", (_, _) => Safely(() => ApplyLandBrush((LandBrush)brush.SelectedItem,
            LandNumber(radius.Text, 10, 100, "Radius"),
            brush.SelectedItem is LandBrush.Raise or LandBrush.Lower ? LandNumber(metres.Text, .1, 100, "Height change") : 0)));
        apply.IsEnabled = !_readOnly;
        panel.Children.Add(apply);
        panel.Children.Add(Theme.Heading("Generate terrain"));
        var form = new ComboBox
        {
            ItemsSource = Enum.GetValues<CraftLandForm>().Select(f => new Choice<CraftLandForm>(LandFormations.DisplayName(f), f)).ToArray(),
            SelectedIndex = 0
        };
        var width = AuthorField("2", 1);
        var depth = AuthorField("2", 1);
        var elevation = AuthorField("126", 8);
        var relief = AuthorField("45", 6);
        var azimuth = AuthorField("25", 4);
        var paintBySlope = new CheckBox { Content = "Auto-paint strata by slope & formation", IsChecked = true, Margin = new Thickness(0, 6, 0, 4) };
        panel.Children.Add(Row("Landform", form));
        panel.Children.Add(Row("Width (blocks)", width));
        panel.Children.Add(Row("Depth (blocks)", depth));
        panel.Children.Add(Row("Base height (m)", elevation));
        panel.Children.Add(Row("Relief (m)", relief));
        panel.Children.Add(Row("Azimuth (°)", azimuth));
        panel.Children.Add(paintBySlope);
        var generate = Theme.Button("Generate terrain", (_, _) => Safely(() => GenerateLand(
            ((Choice<CraftLandForm>)form.SelectedItem).Value,
            (int)LandNumber(width.Text, 1, 8, "Width"), (int)LandNumber(depth.Text, 1, 8, "Depth"),
            LandNumber(elevation.Text, -1000, 10000, "Base height"), LandNumber(relief.Text, 0, 1000, "Relief"),
            LandNumber(azimuth.Text, 0, 360, "Azimuth"), paintBySlope.IsChecked == true)));
        generate.IsEnabled = !_readOnly;
        panel.Children.Add(generate);
        panel.Children.Add(Theme.Heading("Play on this land"));
        panel.Children.Add(Theme.Note("The game draws the land from its own cell_1.dat, not from the server: a world with new land shows it only in a game " +
            "that has it. This puts this world's land into World Craft 3's copy of the Legions game (made on first use, about 3.6 GB; the installed game " +
            "is never changed). Then set AC2ModL's game folder to that copy. Close the game first."));
        var install = Theme.Button("Put land in the game copy", async (sender, _) =>
        {
            var button = (Button)sender;
            button.IsEnabled = false;
            try { await InstallLand(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Say(ex.Message, true); }
            finally { button.IsEnabled = !_readOnly; }
        }, "Writes the land you made into the game copy at " + ClimateApply.CopyFolder);
        install.IsEnabled = !_readOnly;
        panel.Children.Add(install);
        ShowPlays();
        panel.Children.Add(_plays);
        var launcherRow = new WrapPanel();
        void Switch(string folder, string done)
        {
            try { LauncherSettings.SetGameFolder(folder); Say(done); }
            catch (IOException ex) { Say(ex.Message, true); }
            ShowPlays();
        }
        launcherRow.Children.Add(Theme.Button("AC2ModL: play the copy", (_, _) => Switch(ClimateApply.CopyFolder,
            "AC2ModL now plays World Craft 3's game copy (its land and climate). Start AC2ModL and PLAY."), "AC2ModL must be closed"));
        launcherRow.Children.Add(Theme.Button("AC2ModL: play the installed game", (_, _) => Switch(CraftWorld.LegionsInstall(),
            "AC2ModL plays the installed Legions game again."), "AC2ModL must be closed"));
        panel.Children.Add(launcherRow);
        panel.Children.Add(Theme.Heading("Terrain archive"));
        panel.Children.Add(Theme.Note("Export a new cell_1.dat for a separate game copy. Test it with the server and clients using the same archive."));
        var export = Theme.Button("Export cell archive…", async (sender, _) =>
        {
            var button = (Button)sender;
            button.IsEnabled = false;
            try { await ExportLand(); }
            catch (Exception ex) when (NativeModels.CanSkip(ex)) { Say(ex.Message, true); }
            finally { button.IsEnabled = !_readOnly; }
        });
        export.IsEnabled = !_readOnly;
        panel.Children.Add(export);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static double LandNumber(string input, double min, double max, string label) =>
        double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) && double.IsFinite(number) && number >= min && number <= max
            ? number : throw new InvalidDataException($"{label} must be between {min} and {max}.");

    private void RefreshLandMaterials()
    {
        var selected = (_landMaterial.SelectedItem as LandMaterial)?.Type;
        var materials = _scene.Models?.Landscape.Materials.Select(m => new LandMaterial(m.Type, m.Texture, m.Picture)).ToArray() ?? [];
        _landMaterial.ItemsSource = materials;
        _landMaterial.SelectedItem = materials.FirstOrDefault(m => m.Type == selected) ?? materials.FirstOrDefault();
    }

    private (Terrain Terrain, double X, double Y) LandFocus()
    {
        if (_readOnly || _scene.Land is not { } terrain || _scene.LastGround is not { } point)
            throw new InvalidDataException("Open an editable world with a land map and click the ground first.");
        return (terrain, point.X, point.Y);
    }

    private void ApplyLandBrush(LandBrush brush, double radius, double metres)
    {
        var (terrain, x, y) = LandFocus();
        var material = (_landMaterial.SelectedItem as LandMaterial)?.Type;
        if (brush == LandBrush.Paint && material is null) throw new InvalidDataException("Choose an installed terrain texture.");
        var edits = new Dictionary<int, CraftLandVertex>(_document.Land ?? []);
        var level = terrain.SurfaceHeight(x, y) ?? _scene.LastGround!.Value.Z;
        for (var vx = Math.Max(0, (int)Math.Ceiling((x - radius) / terrain.Spacing)); vx <= Math.Min(terrain.LastVertex, (x + radius) / terrain.Spacing); vx++)
            for (var vy = Math.Max(0, (int)Math.Ceiling((y - radius) / terrain.Spacing)); vy <= Math.Min(terrain.LastVertex, (y + radius) / terrain.Spacing); vy++)
            {
                var dx = vx * terrain.Spacing - x;
                var dy = vy * terrain.Spacing - y;
                var distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance > radius || !EditableVertex(vx, vy, terrain) || terrain.HeightAtVertex(vx, vy) is not { } height) continue;
                var key = CraftLandVertex.Key(vx, vy, terrain.Subdiv);
                var previous = edits.GetValueOrDefault(key);
                if (brush == LandBrush.Restore) { edits.Remove(key); continue; }
                if (brush == LandBrush.Paint) { edits[key] = previous with { Material = material }; continue; }
                var weight = 1 - distance / radius;
                var wanted = brush switch
                {
                    LandBrush.Raise => height + metres * weight,
                    LandBrush.Lower => height - metres * weight,
                    LandBrush.Level => level,
                    _ => SmoothGaussian(terrain, vx, vy, height, weight)
                };
                edits[key] = previous with { Height = terrain.ClosestHeight(wanted) };
            }
        CommitLand(edits, $"{brush} brush applied.");
    }

    private static double SmoothGaussian(Terrain terrain, int vx, int vy, double centerHeight, double weight)
    {
        double sum = 0, norm = 0;
        for (var ox = -2; ox <= 2; ox++)
            for (var oy = -2; oy <= 2; oy++)
            {
                if (terrain.HeightAtVertex(vx + ox, vy + oy) is not { } sample) continue;
                var w = (ox * ox + oy * oy) switch { 0 => 4.0, 1 => 3.0, 2 => 2.0, 4 => 1.0, 5 => 1.0, _ => 0.5 };
                sum += sample * w;
                norm += w;
            }
        var target = norm > 0 ? sum / norm : centerHeight;
        return centerHeight * (1 - weight) + target * weight;
    }

    private bool EditableVertex(int x, int y, Terrain terrain) => _document.Editor.Extent is not { } area ||
        x >= area.MinX * terrain.Cells && x <= (area.MinX + area.Width) * terrain.Cells && y >= area.MinY * terrain.Cells && y <= (area.MinY + area.Height) * terrain.Cells;

    private void GenerateLand(CraftLandForm form, int width, int depth, double elevation, double relief, double azimuthDegrees, bool paintBySlope)
    {
        var (terrain, x, y) = LandFocus();
        var startX = Math.Clamp((int)(x / Terrain.Block) - width / 2, 0, 256 - width) * terrain.Cells;
        var startY = Math.Clamp((int)(y / Terrain.Block) - depth / 2, 0, 256 - depth) * terrain.Cells;
        var endX = startX + width * terrain.Cells;
        var endY = startY + depth * terrain.Cells;
        if (!EditableVertex(startX, startY, terrain) || !EditableVertex(endX, endY, terrain))
            throw new InvalidDataException("The generated area must fit inside the project. Choose fewer blocks or click nearer its centre.");
        var edits = new Dictionary<int, CraftLandVertex>(_document.Land ?? []);
        var manualMaterial = (_landMaterial.SelectedItem as LandMaterial)?.Type;
        var landscape = _scene.Models?.Landscape;
        var azimuthRad = azimuthDegrees * Math.PI / 180.0;
        var seed = unchecked(startX * 73856093 ^ startY * 19349663 ^ (int)form * 83492791);
        for (var vx = startX + 1; vx < endX; vx++)
            for (var vy = startY + 1; vy < endY; vy++)
            {
                if (terrain.HeightAtVertex(vx, vy) is not { } height) continue;
                var u = (double)(vx - startX) / (endX - startX);
                var v = (double)(vy - startY) / (endY - startY);
                var edge = Math.Min(Math.Min(vx - startX, endX - vx), Math.Min(vy - startY, endY - vy));
                var t = Math.Min(edge / (2.0 * terrain.Subdiv), 1.0);
                var blend = t * t * (3 - 2 * t);
                var (profile, zone) = LandFormations.Sample(form, u, v, azimuthRad, seed);
                var key = CraftLandVertex.Key(vx, vy, terrain.Subdiv);
                var previous = edits.GetValueOrDefault(key);
                var index = terrain.ClosestHeight(height * (1 - blend) + (elevation + relief * profile) * blend);
                var painted = paintBySlope && blend > 0.35
                    ? landscape?.SuggestMaterial(zone) ?? manualMaterial ?? previous.Material
                    : (blend == 1 ? manualMaterial ?? previous.Material : previous.Material);
                edits[key] = new CraftLandVertex(index, painted);
            }
        CommitLand(edits, $"Generated {LandFormations.DisplayName(form)} across {width} × {depth} landblocks.");
    }

    private void CommitLand(Dictionary<int, CraftLandVertex> edits, string message)
    {
        if (edits.Count > CraftLandVertex.Limit) throw new InvalidDataException("This project has reached its terrain edit limit.");
        if (edits.Count == (_document.Land?.Count ?? 0) && edits.All(p => _document.Land?.GetValueOrDefault(p.Key) == p.Value))
        { Say("No terrain vertices changed."); return; }
        PushUndo();
        var standing = StartsOnGround(); // starts on the land keep standing on it as it rises or sinks
        _document.Land = edits.Count > 0 ? edits : null;
        RefreshLandEdits();
        if (Reground(standing) > 0) { ShowStart(); _scene.DrawStarts(); }
        Dirty($"{message} {edits.Count:N0} edited vertices in this draft.");
    }

    private void RefreshLandEdits()
    {
        if (_scene.Land is not { } terrain || ReferenceEquals(terrain.Edits, _document.Land)) return;
        terrain.Edits = _document.Land;
        _scene.ReloadLandscape();
    }

    /// <summary>Puts this world's land (as it is in the editor) into World Craft 3's game copy, making the copy first if it is not there.</summary>
    private async Task InstallLand()
    {
        var edits = _document.Land is { Count: > 0 } land ? new Dictionary<int, CraftLandVertex>(land) : null;
        if (edits is null && !File.Exists(Path.Combine(ClimateApply.CopyFolder, TerrainArchive.Baseline)))
        { Say("This world has no land edits: the game's own land is already what players see.", true); return; }
        if (!ClimateApply.CopyExists)
        {
            var answer = MessageBox.Show(this, "The land is written into a COPY of the Legions game, never the installed game. World Craft 3 has not made " +
                "its copy yet. Make it now? It copies the whole game (about 3.6 GB) to " + ClimateApply.CopyFolder + " and takes a minute or two.",
                "Legions game copy", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) { Say("No land put in: it needs the game copy."); return; }
            await ClimateApply.MakeCopyAsync(new Progress<string>(text => Say(text)), CancellationToken.None);
        }
        if (StartGaps() is { Count: > 0 } gaps)
            Say($"Note: {string.Join(", ", gaps)} {(gaps.Count == 1 ? "has" : "have")} no start here. Press P on the land so every race starts on it.", true);
        Say("Putting the land in the game copy (building and checking the archive takes a minute)…");
        var title = _savedAs ?? _world.Title;
        var message = await Task.Run(() => TerrainArchive.Install(ClimateApply.CopyFolder, edits, title));
        Say(message);
        if (edits is null || LauncherSettings.Plays(ClimateApply.CopyFolder)) return;
        if (MessageBox.Show(this, message + "\n\nAC2ModL plays " + LauncherSettings.GameFolder() + ". Make it play this copy now, so you arrive on this land? " +
                "(AC2ModL must be closed. The Land tab can switch it back to the installed game.)", "Land in the game copy",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { LauncherSettings.SetGameFolder(ClimateApply.CopyFolder); Say("AC2ModL now plays World Craft 3's game copy, with this land. Start AC2ModL and PLAY."); }
        catch (IOException ex) { Say(ex.Message, true); }
        ShowPlays();
    }

    private async Task ExportLand()
    {
        if (_document.Land is not { Count: > 0 } edits || !CraftWorld.IsGameFolder(_world.GameFolder))
            throw new InvalidDataException("Make a terrain edit in a world with a known game folder first.");
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export terrain to a new archive", FileName = "cell_1.dat", DefaultExt = ".dat",
            Filter = "AC2 cell archive (*.dat)|*.dat", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        var count = await Task.Run(() => TerrainArchive.Export(_world.GameFolder, path, edits));
        Say($"Exported and verified {count:N0} landblocks in {Path.GetFileName(path)}.");
    }
}
