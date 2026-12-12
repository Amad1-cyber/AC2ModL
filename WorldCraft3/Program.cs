using System.Windows;

namespace WorldCraft3;

/// <summary>
/// MOD-AC2 World Craft 3: World Craft 1's 3D editor for Asheron's Call 2: Legions worlds (landscape, props, NPCs, enemies, portals,
/// lifestones, regions, species starts, climate). Started on its own it lists the worlds on this PC and opens the Legions world the AC2ModL
/// launcher hosts; the launcher can also start it on a world:
///   --world DIR    a Legions world's folder (the launcher's: %LOCALAPPDATA%\AC2ModL\servers\legions-world)
///   --server DIR   a server engine's folder
///   --game DIR     the world's game folder, where the world does not name it
///   --legions      open the Legions world the launcher hosts, without the picker
///   --snapshot PNG draw the editor into a picture and close (the tests; nothing is written); with --outline all (or kinds such as
///                  Enemy,NPC) the Show strip's outlines are on, and --select selects them
///   --land-install FILE DIR   put the land of a world-craft.json FILE into the Legions game copy DIR (the Land tab's "Put land in the game
///                  copy"; never the installed game), print what was done and close
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Apply(app);
        string? Arg(string name) { var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        try
        {
            var landAt = Array.FindIndex(args, a => a.Equals("--land-install", StringComparison.OrdinalIgnoreCase));
            if (landAt >= 0)
            {
                if (landAt + 2 >= args.Length) { Console.Error.WriteLine("--land-install needs a world-craft.json and a game copy's folder."); return 2; }
                try
                {
                    var document = MODAC2.WorldCraft.CraftDocument.Load(args[landAt + 1]);
                    var holder = Path.GetDirectoryName(Path.GetFullPath(args[landAt + 1]))!;
                    // A project's title (project.json), an AC2Worlds world's folder name, or the world folder's name.
                    var title = File.Exists(Path.Combine(holder, "project.json")) ? CraftWorld.FromProject(holder).Title : Path.GetFileName(holder);
                    Console.WriteLine(TerrainArchive.Install(args[landAt + 2], document.Land, title));
                    return 0;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
                { Console.Error.WriteLine(e.Message); return 1; }
            }
            var game = Arg("--game");
            CraftWorld? world = Arg("--world") is { } folder ? CraftWorld.FromFolder(folder)
                : Arg("--server") is { } server ? CraftWorld.FromServer(server, game)
                : Arg("--project") is { } project ? CraftWorld.FromProject(project)
                : args.Contains("--legions", StringComparer.OrdinalIgnoreCase) ? CraftWorld.FromLegionsWorld() : null;
            if (world is not null && game is not null) world = world with { GameFolder = game };
            if (Arg("--snapshot") is { } png)
            {
                if (world is null) { Console.Error.WriteLine("--snapshot needs --world, --server or --legions."); return 2; }
                new MainWindow(world, viewOnly: true).Snapshot(png, Arg("--tab"), args.Contains("--top", StringComparer.OrdinalIgnoreCase),
                    args.Contains("--layers", StringComparer.OrdinalIgnoreCase), Arg("--view"), Arg("--outline"),
                    args.Contains("--select", StringComparer.OrdinalIgnoreCase));
                return 0;
            }
            var viewOnly = false;
            if (world is null) world = WorldPicker.Choose(out viewOnly);
            if (world is null || (!viewOnly && !Access.Unlock(world, null))) return 0;
            // A world never started (or straight from a game folder) is read from its game data first; whatever cannot be read, the
            // editor still opens with what the world has.
            if (Prepare.Run(world, null) is { } problem)
                MessageBox.Show(problem + " World Craft opens with what this world has: its saved edits, climate and starts.", "World Craft 3",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            var main = new MainWindow(world, viewOnly: viewOnly);
            app.ShutdownMode = ShutdownMode.OnMainWindowClose; app.MainWindow = main;
            return app.Run(main);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(e.Message, "World Craft 3", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }
}
