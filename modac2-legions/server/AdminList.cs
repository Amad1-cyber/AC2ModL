using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The accounts allowed the host's commands from game chat (<c>admins.json</c> beside the saved characters: a list of account
/// names, compared without regard to case). Read at every use, so a change by the host (or by an admin) applies at once.
/// A file that cannot be read gives no admins rather than a guess.
/// </summary>
internal sealed class AdminList(string path)
{
    public string FilePath { get; } = Path.GetFullPath(path);

    public IReadOnlyList<string> Names()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            return (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath)) ?? [])
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Path.GetFileName(FilePath)} cannot be read ({ex.Message}): nobody has the host's commands in chat until it is fixed.");
            return [];
        }
    }

    public bool Contains(string account) => account.Length > 0 && Names().Contains(account.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds or removes an account; false when nothing changed.</summary>
    public bool Change(string account, bool admin)
    {
        var names = Names().ToList();
        var had = names.RemoveAll(n => n.Equals(account.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
        if (admin) names.Add(account.Trim());
        if (had == admin) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, overwrite: true);
        return true;
    }
}
