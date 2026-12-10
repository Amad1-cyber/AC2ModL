using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AC2ModL;

/// <summary>One account the launcher knows about: who it is, where it plays, and what it has been used for.</summary>
internal sealed class AccountEntry
{
    public string Name { get; set; } = "";

    /// <summary><see cref="AccountBook.Legions"/> or <see cref="AccountBook.Kingsland"/>: the area the account belongs to.</summary>
    public string Area { get; set; } = AccountBook.Legions;

    /// <summary>Shown for reference: your host for Legions, the world's address for Kingsland.</summary>
    public string Server { get; set; } = "";

    /// <summary>"typed" (added by hand), "played" (recorded when it was first used), "player" (imported from the Player's saved sign-in) or "copied".</summary>
    public string Source { get; set; } = "typed";

    public DateTime Added { get; set; } = DateTime.Now;
    public DateTime? LastPlayed { get; set; }
    public int Sessions { get; set; }
    public long PlaySeconds { get; set; }

    /// <summary>
    /// The saved password, sealed with Windows data protection for this Windows user (base64), or empty when none is saved.
    /// Never the password itself: see <see cref="AccountBook.SavePassword"/>.
    /// </summary>
    public string SavedPassword { get; set; } = "";

    [JsonIgnore]
    public bool HasPassword => SavedPassword.Length > 0;
}

/// <summary>
/// The launcher's account book (%APPDATA%\AC2ModL\accounts.json): account names, the area and server each belongs to, and a running
/// record of use (sessions and play time). It holds names only. Direct Legions launches take no password, and a mod-ac2.net
/// password never leaves the Player's own sealed storage.
/// </summary>
internal sealed class AccountBook
{
    public const string Legions = "legions";
    public const string Kingsland = "kingsland";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public List<AccountEntry> Entries { get; set; } = [];

    private string _path = DefaultPath;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AC2ModL", "accounts.json");

    public static AccountBook Load(string? path = null)
    {
        path ??= DefaultPath;
        AccountBook book;
        try
        {
            book = File.Exists(path) ? JsonSerializer.Deserialize<AccountBook>(File.ReadAllText(path)) ?? new AccountBook() : new AccountBook();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { book = new AccountBook(); }
        book._path = path;
        book.Entries ??= [];
        return book;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the book is a convenience; never block play on it */ }
    }

    public AccountEntry? Find(string area, string name) =>
        Entries.FirstOrDefault(e => e.Area == area && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The existing entry for this account, or a new one. Does not save; callers save once their change is complete.</summary>
    public AccountEntry Add(string area, string name, string server, string source)
    {
        var existing = Find(area, name);
        if (existing is not null)
        {
            if (existing.Server.Length == 0) existing.Server = server;
            return existing;
        }
        var entry = new AccountEntry { Name = name, Area = area, Server = server, Source = source };
        Entries.Add(entry);
        return entry;
    }

    public bool Remove(AccountEntry entry)
    {
        var removed = Entries.Remove(entry);
        if (removed) Save();
        return removed;
    }

    public IEnumerable<AccountEntry> For(string area) =>
        Entries.Where(e => e.Area == area).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>A session starts: records the account (adding it if this is its first use) and counts the session.</summary>
    public AccountEntry RecordStart(string area, string name, string server)
    {
        var entry = Add(area, name, server, "played");
        entry.Sessions++;
        entry.LastPlayed = DateTime.Now;
        Save();
        return entry;
    }

    /// <summary>A session ends: adds how long it lasted.</summary>
    public void RecordEnd(string area, string name, TimeSpan played)
    {
        var entry = Find(area, name);
        if (entry is null || played <= TimeSpan.Zero) return;
        entry.PlaySeconds += (long)played.TotalSeconds;
        Save();
    }

    // ---------------------------------------------------------------- saved passwords

    public const int PasswordMax = 128;

    /// <summary>What a sealed password is bound to, so it cannot be copied onto another account's entry.</summary>
    private static byte[] Entropy(AccountEntry entry) =>
        Encoding.UTF8.GetBytes($"AC2ModL|{entry.Area}|{entry.Name.ToLowerInvariant()}");

    /// <summary>Seals the password for this Windows user and saves it. The plain text is not kept anywhere.</summary>
    public void SavePassword(AccountEntry entry, string password)
    {
        var plain = Encoding.UTF8.GetBytes(password);
        try { entry.SavedPassword = Convert.ToBase64String(Dpapi.Protect(plain, Entropy(entry))); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        Save();
    }

    /// <summary>The saved password, or null when none is saved or it cannot be read here (another Windows user or PC).</summary>
    public string? ReadPassword(AccountEntry entry)
    {
        if (!entry.HasPassword) return null;
        byte[]? plain = null;
        try
        {
            plain = Dpapi.Unprotect(Convert.FromBase64String(entry.SavedPassword), Entropy(entry));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
        finally { if (plain is not null) CryptographicOperations.ZeroMemory(plain); }
    }

    public void ForgetPassword(AccountEntry entry)
    {
        if (!entry.HasPassword) return;
        entry.SavedPassword = "";
        Save();
    }

    public int TotalSessions => Entries.Sum(e => e.Sessions);
    public long TotalPlaySeconds => Entries.Sum(e => e.PlaySeconds);

    public static string FormatPlay(long seconds) => seconds switch
    {
        <= 0 => "none",
        < 60 => "<1m",
        < 3600 => $"{seconds / 60}m",
        _ => $"{seconds / 3600}h {seconds % 3600 / 60:00}m",
    };
}
