using System.Diagnostics;
using System.Text.Json;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// A Legions world World Craft can edit: its World Craft document, the editor-runtime folder its server writes (catalog.json, terrain.bin,
/// players.json) and its game folder. The world the AC2ModL launcher hosts keeps them in its world folder
/// (%LOCALAPPDATA%\AC2ModL\servers\legions-world: world-craft.json, editor-runtime\, and the Legions data in dats\); the engine puts them
/// there by itself when it is started with that folder's characters.json, so the launcher needs no setting for it.
/// </summary>
internal sealed record CraftWorld(string Title, string Kind, string CraftFile, string Runtime, string GameFolder)
{
    internal sealed record GameSource(string Name, string Folder)
    {
        public override string ToString() => Name;
    }
    public const string Legions = "Legions", ServerFolder = "Server folder",
        GameData = "Game folder: edits stay in World Craft until sent to a world";
    public bool IsLegions => Kind == Legions;
    public string Catalog => Path.Combine(Runtime, "catalog.json");
    public string Visuals => Path.Combine(Runtime, "visuals.json");
    public string TerrainFile => Path.Combine(Runtime, "terrain.bin");
    public string Players => Path.Combine(Runtime, "players.json");
    public string Backups => Path.Combine(Path.GetDirectoryName(CraftFile)!, "craft-backups");
    public override string ToString() => $"{Title} ({Kind})";

    /// <summary>The peoples of Asheron's Call 2: Legions, as the engine names them (Fallen Kings had the first three).</summary>
    public static readonly string[] Species = ["Human", "Lugian", "Tumerok", "Empyrean", "Drudge"];

    // ---- where the Legions world lives on this PC ----------------------------------------------------------------------------

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    /// <summary>The AC2ModL launcher's server folder: the engine and the world's data (the launcher's own LocalWorld.Root).</summary>
    public static string ServersRoot => Path.Combine(LocalAppData, "AC2ModL", "servers");
    public static string LegionsWorldFolder => Path.Combine(ServersRoot, "legions-world");
    public static string LegionsEngineFolder => Path.Combine(ServersRoot, "modac2-legions", "build", "server");
    public static string LegionsEngineExe => Path.Combine(LegionsEngineFolder, "MODAC2.Server.exe");
    /// <summary>World Craft 3's own folder: the edits of a world opened straight from a game folder, projects, and client copies.</summary>
    public static string OwnRoot => Path.Combine(LocalAppData, "AC2ModL", "World Craft 3");
    public static string OwnWorldsRoot => Path.Combine(OwnRoot, "Worlds");
    private static string ProjectsRoot => Path.Combine(OwnWorldsRoot, "Projects");
    /// <summary>Writable copies of the Legions client, where a climate can be applied without touching the installed game.</summary>
    public static string ClientCopiesRoot => Path.Combine(OwnRoot, "Clients");

    /// <summary>The Legions game folder the launcher is set to (its settings.json), else the usual install.</summary>
    public static string LegionsInstall()
    {
        var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Turbine", "Asheron's Call 2 - Legions");
        try
        {
            var settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AC2ModL", "settings.json");
            if (File.Exists(settings))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(settings));
                if (doc.RootElement.TryGetProperty("GameFolder", out var folder) && folder.GetString() is { Length: > 0 } configured && IsGameFolder(configured))
                    return configured;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return usual;
    }

    /// <summary>The world the AC2ModL launcher hosts (or any folder laid out like it: characters.json beside a dats folder).</summary>
    public static CraftWorld FromLegionsWorld(string? worldFolder = null)
    {
        var folder = Path.GetFullPath(worldFolder ?? LegionsWorldFolder);
        var dats = Path.Combine(folder, "dats");
        var title = folder.Equals(Path.GetFullPath(LegionsWorldFolder), StringComparison.OrdinalIgnoreCase) ? "Legions" : Path.GetFileName(folder);
        return new(title, Legions, Path.Combine(folder, "world-craft.json"), Path.Combine(folder, "editor-runtime"), IsGameFolder(dats) ? dats : LegionsInstall());
    }

    public static bool IsLegionsWorldFolder(string folder) =>
        File.Exists(Path.Combine(folder, "characters.json")) && Directory.Exists(Path.Combine(folder, "dats"));

    /// <summary>A server's own folder (the one holding MODAC2.Server.exe). The Legions engine's own folder is the Legions world.</summary>
    public static CraftWorld FromServer(string serverFolder, string? game = null, string? title = null)
    {
        var folder = Path.GetFullPath(serverFolder).TrimEnd(Path.DirectorySeparatorChar);
        if (folder.Equals(Path.GetFullPath(LegionsEngineFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) && Directory.Exists(LegionsWorldFolder))
            return FromLegionsWorld();
        game ??= IsGameFolder(Path.Combine(folder, "dats")) ? Path.Combine(folder, "dats") : LegionsInstall();
        return new(title ?? Path.GetFileName(folder), ServerFolder, Path.Combine(folder, "content", "world-craft.json"), Path.Combine(folder, "editor-runtime"), game);
    }

    /// <summary>Whatever folder was chosen: the Legions world folder, a server folder, a Legions game folder, a project, or a folder holding an editor-runtime.</summary>
    public static CraftWorld FromFolder(string folder)
    {
        if (File.Exists(Path.Combine(folder, "project.json"))) return FromProject(folder);
        if (IsLegionsWorldFolder(folder)) return FromLegionsWorld(folder);
        if (File.Exists(Path.Combine(folder, "MODAC2.Server.exe"))) return FromServer(folder);
        if (IsGameFolder(folder)) return FromGame(folder);
        if (Directory.Exists(Path.Combine(folder, "editor-runtime")))
            return new(Path.GetFileName(Path.GetFullPath(folder)), ServerFolder, Path.Combine(folder, "world-craft.json"), Path.Combine(folder, "editor-runtime"), LegionsInstall());
        throw new IOException("Choose a Legions world folder (with characters.json and dats), a server folder (with MODAC2.Server.exe), a Legions " +
                              "game folder (with portal.dat and cell_1.dat) or a folder holding an editor-runtime.");
    }

    /// <summary>A folder holding the game's own world data (the installed Legions, a copy of it, or a world's dats folder).</summary>
    public static bool IsGameFolder(string folder) =>
        File.Exists(Path.Combine(folder, "portal.dat")) && File.Exists(Path.Combine(folder, "cell_1.dat"));

    internal static List<GameSource> GameSources(string? worldGame = null)
    {
        var options = new List<GameSource>();
        if (worldGame is { Length: > 0 } && IsGameFolder(worldGame)) options.Add(new GameSource("World game data", worldGame));
        var world = Path.Combine(LegionsWorldFolder, "dats");
        if (IsGameFolder(world)) options.Add(new GameSource("Legions world data", world));
        var install = LegionsInstall();
        if (IsGameFolder(install)) options.Add(new GameSource("Installed Legions", install));
        if (Directory.Exists(ClientCopiesRoot))
            foreach (var folder in Directory.EnumerateDirectories(ClientCopiesRoot).Where(IsGameFolder).OrderBy(f => f))
                options.Add(new GameSource($"Legions client copy · {Path.GetFileName(folder)}", folder));
        return options.DistinctBy(source => Path.GetFullPath(source.Folder), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private sealed record ProjectInfo(string Title, string GameFolder);

    internal static CraftWorld FromProject(string directory)
    {
        var folder = Path.GetFullPath(directory);
        var profile = JsonSerializer.Deserialize<ProjectInfo>(File.ReadAllText(Path.Combine(folder, "project.json")))
            ?? throw new InvalidDataException("The World Craft project has no settings.");
        return new(profile.Title, GameData, Path.Combine(folder, "world-craft.json"), Path.Combine(folder, "editor-runtime"), profile.GameFolder);
    }

    internal static CraftWorld CreateProject(string title, string gameFolder, int blocksWide, int blocksHigh, int block, double x, double y)
    {
        title = title.Trim();
        if (title.Length is < 1 or > 64 || title.Any(char.IsControl)) throw new InvalidDataException("Enter a world name of 1–64 characters.");
        if (blocksWide is < 1 or > 256 || blocksHigh is < 1 or > 256 || block is < 0 or > 0xFFFF ||
            !double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x >= Terrain.Block || y < 0 || y >= Terrain.Block)
            throw new InvalidDataException("Use a size of 1–256 landblocks per side, a four-digit hexadecimal start landblock and X/Y from 0 to less than 160 metres.");
        gameFolder = Path.GetFullPath(gameFolder);
        if (!IsGameFolder(gameFolder)) throw new InvalidDataException("Choose an installed Legions or Legions client copy folder.");

        var folder = Path.Combine(ProjectsRoot, Guid.NewGuid().ToString("N"));
        var world = new CraftWorld(title, GameData, Path.Combine(folder, "world-craft.json"), Path.Combine(folder, "editor-runtime"), gameFolder);
        var wx = (block >> 8) * Terrain.Block + x;
        var wy = (block & 255) * Terrain.Block + y;
        var (cell, localX, localY) = SceneView.CellAt(wx, wy);
        var point = new CraftPoint { Cell = cell, X = localX, Y = localY };
        using (var assets = NativeModels.Open(world))
            point.Z = (float)(assets?.StartHeight(point.CellId, x, y) ?? throw new InvalidDataException("No outdoor surface was found at that start."));

        var extent = new CraftExtent(Math.Clamp((block >> 8) - blocksWide / 2, 0, 256 - blocksWide),
            Math.Clamp((block & 255) - blocksHigh / 2, 0, 256 - blocksHigh), blocksWide, blocksHigh);
        var document = new CraftDocument { Editor = new CraftEditorState { Extent = extent } };
        foreach (var species in Species) document.PlayerStarts[species] = CraftDocument.Clone(point);
        document.Save(world.CraftFile);
        File.WriteAllText(Path.Combine(folder, "project.json"), JsonSerializer.Serialize(new ProjectInfo(title, gameFolder)));
        return world;
    }

    /// <summary>
    /// A Legions world straight from a game folder: nobody has to host it first. Its edits live in World Craft's own folder for that game
    /// folder; any server given that world-craft.json (--world-craft) applies them.
    /// </summary>
    public static CraftWorld FromGame(string gameFolder)
    {
        var game = Path.GetFullPath(gameFolder).TrimEnd(Path.DirectorySeparatorChar);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(game.ToLowerInvariant())))[..12];
        var name = string.Concat(Path.GetFileName(game).Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-')).Trim();
        var folder = Path.Combine(OwnWorldsRoot, $"{(name.Length > 0 ? name : "Game")}-{key}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "game-folder.txt"), game);
        return new(Path.GetFileName(game), GameData, Path.Combine(folder, "world-craft.json"), Path.Combine(folder, "editor-runtime"), game);
    }

    /// <summary>
    /// The worlds on this PC: the Legions world the launcher hosts, the projects World Craft made, and every Legions game folder found (the
    /// world's own dats, the installed game, client copies, and those World Craft opened before).
    /// </summary>
    public static List<CraftWorld> Discover()
    {
        var found = new List<CraftWorld>();
        void Try(Func<CraftWorld> make) { try { found.Add(make()); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { } }
        if (IsLegionsWorldFolder(LegionsWorldFolder)) Try(() => FromLegionsWorld());
        if (Directory.Exists(ProjectsRoot))
            foreach (var project in Directory.EnumerateDirectories(ProjectsRoot).Where(d => File.Exists(Path.Combine(d, "project.json"))))
                Try(() => FromProject(project));
        var games = new List<string>(found.Select(w => w.GameFolder));
        games.AddRange(GameSources().Select(source => source.Folder));
        if (Directory.Exists(OwnWorldsRoot))
            foreach (var marker in Directory.EnumerateFiles(OwnWorldsRoot, "game-folder.txt", SearchOption.AllDirectories))
                try { games.Add(File.ReadAllText(marker).Trim()); } catch (IOException) { }
        // The world's own dats folder is the Legions world already; a game folder is listed once, whichever way it was found.
        var legionsDats = Path.GetFullPath(Path.Combine(LegionsWorldFolder, "dats")).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var game in games.Where(g => g.Length > 0 && IsGameFolder(g)).Select(g => Path.GetFullPath(g).TrimEnd(Path.DirectorySeparatorChar))
                     .Where(g => !g.Equals(legionsDats, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
            Try(() => FromGame(game));
        return found;
    }

    /// <summary>
    /// A server engine that can read this world's data for the editor (--craft-export): the Legions engine the launcher installed, or one
    /// beside this app.
    /// </summary>
    public string? Engine(Version? minimum = null)
    {
        var candidates = new List<string> { LegionsEngineExe, Path.Combine(AppContext.BaseDirectory, "..", "server", "MODAC2.Server.exe") };
        if (Kind is ServerFolder) candidates.Insert(0, Path.Combine(Path.GetDirectoryName(CraftFile)!, "..", "MODAC2.Server.exe"));
        foreach (var exe in candidates.Select(Path.GetFullPath).Where(File.Exists))
        {
            var version = FileVersionInfo.GetVersionInfo(exe);
            if (new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart, version.FilePrivatePart) >=
                (minimum ?? new Version(0, 5, 4, 161))) return exe;
        }
        return null;
    }
}

/// <summary>
/// One editor at a time per world ("real-time locks"): world-craft.lock beside the document names who has it open. A lock whose
/// process has ended on this PC, or that is older than a day, is taken over.
/// </summary>
internal sealed class EditLock : IDisposable
{
    private sealed record Holder(string Machine, string User, int Process, DateTime Since);
    private readonly string _path;
    public bool Held { get; }
    public string? Other { get; }

    public EditLock(string craftFile)
    {
        _path = Path.ChangeExtension(craftFile, ".lock");
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<Holder>(File.ReadAllText(_path)) is { } holder && Alive(holder))
            { Other = $"{holder.User} on {holder.Machine} since {holder.Since.ToLocalTime():HH:mm}"; return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Holder(Environment.MachineName, Environment.UserName, Environment.ProcessId, DateTime.UtcNow)));
            Held = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Other = "another editor (the lock could not be read)"; }
    }

    private static bool Alive(Holder holder)
    {
        if (DateTime.UtcNow - holder.Since > TimeSpan.FromDays(1)) return false;
        if (!holder.Machine.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return true;
        if (holder.Process == Environment.ProcessId) return false;
        try { using var p = Process.GetProcessById(holder.Process); return !p.HasExited && p.ProcessName.Contains("World Craft 3", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    public void Dispose()
    {
        if (!Held) return;
        try { File.Delete(_path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
