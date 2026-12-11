using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace WorldCraft3;

/// <summary>
/// Reading a world for the editor when its server has not written it yet (0.5.4, your "World Craft should be able to open all worlds
/// that are game types, and work with what it has got to edit"): a server engine of build 161 or later loads the world from its game
/// folder with --craft-export, writes the land map and the placements into the world's editor-runtime, and exits. It answers on no
/// network address; the world's own server, if one runs, is not touched.
/// </summary>
internal static class Prepare
{
    /// <summary>Null when the world's data is there (or was just read); otherwise why it could not be read.</summary>
    public static string? Run(CraftWorld world, Window? owner, bool force = false)
    {
        var hasWorld = File.Exists(world.Catalog) && File.Exists(world.TerrainFile);
        var modelEngine = world.Engine(new Version(0, 5, 6, 168));
        if (!force && hasWorld && (File.Exists(world.Visuals) || modelEngine is null || !CraftWorld.IsGameFolder(world.GameFolder)))
            return null;
        if (world.GameFolder.Length == 0 || !CraftWorld.IsGameFolder(world.GameFolder))
            return "This world names no game folder with portal.dat and cell_1.dat, so its land and placements cannot be read.";
        if ((modelEngine ?? world.Engine()) is not { } engine)
            return "No Legions server engine was found to read this world (expected at " + CraftWorld.LegionsEngineExe + "). Install the Legions world with AC2ModL " +
                   "and start it once, then open this world again.";
        var window = new Window { Title = "World Craft", Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(Theme.Heading($"Reading {world.Title}"));
        panel.Children.Add(Theme.Note("The world's land and placements are read from its game data for the editor: about half a minute the first time."));
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8, Margin = new Thickness(4, 8, 4, 4) });
        window.Content = panel;
        string? problem = null;
        window.Loaded += async (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(world.Runtime);
                var info = new ProcessStartInfo(engine) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(engine)! };
                foreach (var arg in new[] { "--craft-export", "--dats", world.GameFolder, "--editor-runtime", world.Runtime, "--world-craft", world.CraftFile })
                    info.ArgumentList.Add(arg);
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                try { await process.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException) { process.Kill(true); problem = "Reading the world took more than five minutes and was stopped."; }
                var text = await output + await errors;
                if (problem is null && (process.ExitCode != 0 || !File.Exists(world.Catalog)))
                    problem = "The engine could not read this world: " +
                              (text.Split('\n').LastOrDefault(l => l.Contains("WRN") || l.Contains("ERR") || l.Contains("Could not"))?.Trim() ?? $"exit {process.ExitCode}");
            }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { problem = e.Message; }
            window.DialogResult = problem is null;
        };
        window.ShowDialog();
        return problem;
    }
}
