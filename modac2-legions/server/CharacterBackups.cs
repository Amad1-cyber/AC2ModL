using System.IO;

namespace MODAC2.Server;

/// <summary>
/// Copies of the saved characters, so a damaged or wrongly edited <c>characters.json</c> can be put back. A copy is made when
/// the server starts and every <see cref="Interval"/> while it runs, into a <c>backups</c> folder next to the file, and only
/// when the file differs from the newest copy. The newest <see cref="Keep"/> copies are kept. To restore one: stop the server,
/// copy the backup over <c>characters.json</c>, start the server again.
/// </summary>
internal static class CharacterBackups
{
    public const int Keep = 20;
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private const string Prefix = "characters-", Suffix = ".json";

    public static string FolderFor(string dataPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath)) ?? ".", "backups");

    /// <summary>The copies, oldest first.</summary>
    public static List<string> List(string dataPath)
    {
        var folder = FolderFor(dataPath);
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, Prefix + "*" + Suffix).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Makes a copy if the file exists and differs from the newest copy, then removes all but the newest <paramref name="keep"/>.
    /// Never throws for a file-system problem: the result says what happened, for the log. Call it on the thread that saves
    /// the file, so a copy never holds the file open while a save replaces it.
    /// </summary>
    public static (bool Ok, string Message) Make(string dataPath, DateTime now, int keep = Keep)
    {
        try
        {
            if (!File.Exists(dataPath)) return (true, "No saved characters to back up yet.");
            var bytes = File.ReadAllBytes(dataPath);
            var existing = List(dataPath);
            if (existing.Count > 0 && File.ReadAllBytes(existing[^1]).AsSpan().SequenceEqual(bytes))
                return (true, $"Character backup: unchanged since {Path.GetFileName(existing[^1])}.");
            var folder = FolderFor(dataPath);
            Directory.CreateDirectory(folder);
            var name = Prefix + now.ToString("yyyyMMdd-HHmmss") + Suffix;
            var target = Path.Combine(folder, name);
            // A second copy in the same second gets "_02", "_03"...: '_' sorts after '.', so the names stay in time order.
            for (var n = 2; File.Exists(target); n++) target = Path.Combine(folder, Prefix + now.ToString("yyyyMMdd-HHmmss") + $"_{n:00}" + Suffix);
            var part = target + ".part";
            File.WriteAllBytes(part, bytes);
            File.Move(part, target);
            var all = List(dataPath);
            var removed = 0;
            foreach (var old in all.Take(Math.Max(0, all.Count - Math.Max(1, keep))))
            {
                File.Delete(old); removed++;
            }
            return (true, $"Backed up the saved characters to {Path.Combine("backups", Path.GetFileName(target))} " +
                          $"({all.Count - removed} kept{(removed > 0 ? $", {removed} older removed" : "")}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"Could not back up the saved characters: {ex.Message}");
        }
    }
}
