using System.IO;
using System.Text.Json;

namespace AC2ModL;

/// <summary>What the launcher remembers between runs (kept in %APPDATA%\AC2ModL\settings.json).</summary>
internal sealed class Settings
{
    public string GameFolder { get; set; } = GameInstall.DefaultFolder;
    public string Account { get; set; } = "";
    public bool ReadOnlyDat { get; set; } = true;

    /// <summary>
    /// Which world PLAY LEGIONS joins: "online" (the Legions side world of www.mod-ac2.net, through the encrypted bridge), "local" (the world on
    /// this PC, started when needed) or "private" (a world a player hosts: <see cref="PrivateWorld"/>).
    /// </summary>
    public string World { get; set; } = "online";

    /// <summary>The private world chosen last: its join link (ws://HOST:PORT/b#CODE or wss://NAME/b#CODE).</summary>
    public string PrivateWorld { get; set; } = "";

    /// <summary>The private worlds joined before, newest first (their join links), for the Join dialog's list.</summary>
    public List<string> RecentPrivateWorlds { get; set; } = new();

    /// <summary>Whether PLAY LEGIONS opens the sign-in dialog first. Off: it starts straight away with the account name on screen.</summary>
    public bool AskSignIn { get; set; } = true;

    /// <summary>Whether the launcher asks www.mod-ac2.net for a newer AC2ModL when it starts (and every half hour while it is open).</summary>
    public bool CheckForUpdates { get; set; } = true;

    public InstalledUpdate? LauncherUpdate { get; set; }
    public InstalledUpdate? EngineUpdate { get; set; }
}

internal sealed record InstalledUpdate(string Version, DateTimeOffset InstalledAt, DateTimeOffset? PublishedAt);

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AC2ModL", "settings.json");

    public static Settings Load()
    {
        try
        {
            // Older versions also kept a Kingsland folder, a Player path and a host/port; those keys are simply ignored now.
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception) { /* a damaged file just means defaults */ }
        return new Settings();
    }

    public static void Save(Settings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Json));
        }
        catch (Exception) { /* settings are a convenience; never block play on them */ }
    }
}
