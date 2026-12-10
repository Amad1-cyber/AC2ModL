using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Accounts the host has banned, kept in <c>bans.json</c> next to the saved characters. The server refuses their logins and the
/// online bridge turns them away with the reason. Read again whenever it is asked, because the two are separate programs.
/// A file that cannot be read cannot say who is banned: the server warns about it at every login instead of keeping quiet, and
/// never overwrites the damaged file (the host's ban and unban commands refuse until it is fixed or removed).
/// </summary>
internal sealed class BanList(string path)
{
    public sealed class Ban
    {
        public DateTimeOffset Since { get; set; }
        public string Reason { get; set; } = "";
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    public string FilePath { get; } = Path.GetFullPath(path);

    /// <summary>The bans, or null when the file exists but cannot be read.</summary>
    public Dictionary<string, Ban>? Read()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(FilePath)) return new(StringComparer.OrdinalIgnoreCase);
                var read = JsonSerializer.Deserialize<Dictionary<string, Ban>>(File.ReadAllText(FilePath)) ?? new();
                return new(read, StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException) { return null; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(20); }
        }
    }

    public Ban? Find(string account) => Read()?.GetValueOrDefault(account.Trim());

    /// <summary>Adds or removes a ban. False when the file is damaged (it is left alone for the host to look at).</summary>
    public bool Change(string account, Ban? ban)
    {
        var bans = Read();
        if (bans is null) return false;
        if (ban is null) bans.Remove(account.Trim()); else bans[account.Trim()] = ban;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(bans, Indented));
        File.Move(temporary, FilePath, overwrite: true);
        return true;
    }
}
