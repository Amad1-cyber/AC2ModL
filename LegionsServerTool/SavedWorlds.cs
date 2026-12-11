using System.Text.Json;

namespace LegionsServerTool;

/// <summary>A world World Craft 3 saved in AC2Worlds: its folder, its world-craft.json and what its world.json says.</summary>
public sealed record SavedWorld(string Name, string Folder, DateTime SavedAt, string From, int Placements, int Starts, int Regions, int Quests, string Note)
{
    public string CraftFile => Path.Combine(Folder, SavedWorlds.CraftFileName);
    public string Summary => $"saved {SavedAt.ToLocalTime():d MMM yyyy HH:mm}  ·  {Placements} placements, {Starts} species starts, {Regions} regions, {Quests} quests" +
                             (Note.Length > 0 ? $"  ·  {Note}" : "");
    public override string ToString() => $"{Name}  ·  {Summary}";
}

/// <summary>
/// The worlds World Craft 3 saves in Desktop\AC2Worlds (10 December 2026, your "let it work to save the world to load into Server Tool
/// Legions"): one folder per world with its world-craft.json and a world.json. NEW WORLD… starts a world from one; LOAD WORLD… puts one into
/// a world the tool hosts (a running world applies it within 2 seconds). World Craft 3 writes the same layout (its SavedWorlds.cs).
/// </summary>
public static class SavedWorlds
{
    public const string CraftFileName = "world-craft.json", InfoFileName = "world.json";

    /// <summary>Desktop\AC2Worlds; AC2WORLDS in the environment points elsewhere (as it does for World Craft 3).</summary>
    public static string Root =>
        Environment.GetEnvironmentVariable("AC2WORLDS") is { Length: > 0 } custom ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AC2Worlds");

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private sealed class Info
    {
        public string Name { get; set; } = "";
        public DateTime SavedAt { get; set; }
        public string From { get; set; } = "";
        public int Placements { get; set; }
        public List<string> Starts { get; set; } = new();
        public int Regions { get; set; }
        public int Quests { get; set; }
        public string Note { get; set; } = "";
    }

    /// <summary>The worlds saved in AC2Worlds, the newest first.</summary>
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

    /// <summary>The name to show for a world-craft.json: its AC2Worlds world's name when it is one, else the file's path.</summary>
    public static string NameOf(string craftFile)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(craftFile)) ?? "";
        return List(Path.GetDirectoryName(folder)).FirstOrDefault(w => Path.GetFullPath(w.Folder).Equals(folder, StringComparison.OrdinalIgnoreCase))?.Name ?? craftFile;
    }

    /// <summary>Why a file is not a World Craft world document, or null when it is one (a JSON object with its Actors list).</summary>
    public static string? Problem(string craftFile)
    {
        if (!File.Exists(craftFile)) return $"{craftFile} is not there.";
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(craftFile));
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("Actors", out var actors) &&
                   actors.ValueKind == JsonValueKind.Array ? null : $"{Path.GetFileName(craftFile)} is not a World Craft world (it has no placements list).";
        }
        catch (JsonException) { return $"{Path.GetFileName(craftFile)} is not a World Craft world (it is not JSON)."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"{craftFile} could not be read: {e.Message}"; }
    }

    /// <summary>
    /// Puts a World Craft 3 world into a hosted world's folder as its world-craft.json: the world's previous one is kept in its craft-backups
    /// folder, and the new one replaces it whole (written beside it, then moved over it), so a running world never reads half a file. The kept
    /// copy, or null when the world had none.
    /// </summary>
    public static string? LoadInto(ServerProfile profile, string craftFile)
    {
        if (Problem(craftFile) is { } problem) throw new InvalidDataException(problem);
        Directory.CreateDirectory(profile.Folder);
        var target = profile.WorldCraftFile;
        if (Path.GetFullPath(craftFile).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return null;
        string? kept = null;
        if (File.Exists(target))
        {
            kept = Path.Combine(profile.Folder, "craft-backups", $"world-craft-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json");
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            File.Copy(target, kept);
        }
        var temporary = target + ".tmp";
        File.Copy(craftFile, temporary, overwrite: true);
        // A copy keeps its source's time; the world notices a change of this file's time (every 2 seconds), so it gets a new one.
        File.SetLastWriteTimeUtc(temporary, DateTime.UtcNow);
        File.Move(temporary, target, overwrite: true);
        return kept;
    }

    /// <summary>
    /// Waits (up to 8 seconds) for a running world's receipt that it applied its world-craft.json as it is now (editor-runtime\craft-applied.json,
    /// stamped with the file's time): (true, its message) applied, (false, why) refused, null when no receipt came.
    /// </summary>
    public static async Task<(bool Applied, string Message)?> WaitAppliedAsync(ServerProfile profile, CancellationToken cancel = default)
    {
        var stamp = File.Exists(profile.WorldCraftFile) ? File.GetLastWriteTimeUtc(profile.WorldCraftFile).Ticks : 0;
        var receipt = Path.Combine(profile.Folder, "editor-runtime", "craft-applied.json");
        for (var i = 0; i < 32; i++)
        {
            await Task.Delay(250, cancel);
            try
            {
                if (!File.Exists(receipt)) continue;
                using var document = JsonDocument.Parse(File.ReadAllText(receipt));
                var root = document.RootElement;
                if (root.GetProperty("Stamp").GetInt64() != stamp) continue;
                return (root.GetProperty("Applied").GetBoolean(), root.GetProperty("Message").GetString() ?? "");
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        return null;
    }
}
