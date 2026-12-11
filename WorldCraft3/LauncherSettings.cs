using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WorldCraft3;

/// <summary>
/// The Legions game folder AC2ModL plays from (GameFolder in its %APPDATA%\AC2ModL\settings.json): the land and the climate are in World Craft 3's
/// game copy, so AC2ModL must start that copy to show them. Only that one setting is changed, and only while AC2ModL is closed (it writes its
/// settings back while it runs); every other setting is kept as it is.
/// </summary>
internal static class LauncherSettings
{
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AC2ModL", "settings.json");

    /// <summary>The folder AC2ModL plays from (its default, the installed game, when it has not saved one).</summary>
    public static string GameFolder()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath))?["GameFolder"]?.GetValue<string>() is { Length: > 0 } folder) return folder;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { }
        return CraftWorld.LegionsInstall();
    }

    public static bool Plays(string folder) =>
        Path.GetFullPath(GameFolder()).TrimEnd(Path.DirectorySeparatorChar).Equals(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static bool LauncherRunning()
    {
        var running = Process.GetProcessesByName("AC2ModL");
        foreach (var process in running) process.Dispose();
        return running.Length > 0;
    }

    /// <summary>Makes AC2ModL play from <paramref name="folder"/>.</summary>
    public static void SetGameFolder(string folder)
    {
        if (!CraftWorld.IsGameFolder(folder) || !File.Exists(Path.Combine(folder, "ac2client.exe")))
            throw new IOException($"{folder} is not a Legions game folder.");
        if (LauncherRunning()) throw new IOException("Close AC2ModL first (it writes its settings back while it is open), then try again.");
        JsonObject root;
        try { root = File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? new JsonObject() : new JsonObject(); }
        catch (JsonException) { throw new IOException($"AC2ModL's settings ({FilePath}) could not be read: choose the folder in AC2ModL instead."); }
        root["GameFolder"] = folder;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".world-craft.tmp";
        File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, true);
    }
}
