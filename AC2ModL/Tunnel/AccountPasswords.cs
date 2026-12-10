using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MODAC2.Server;

/// <summary>
/// Passwords for the accounts of players who join through the online link, kept in <c>accounts.json</c> next to the saved
/// characters. The 2002 game cannot carry one to this server: the 76 bytes its login sends are a CryptoAPI key blob (an RC4
/// session key sealed with the 512-bit RSA key of the original servers, new on every login whatever <c>--ticket</c> says;
/// three real logins captured 2026-11-28), so the host's bridge checks the password before any of the game's traffic passes.
/// <para>
/// The check works like SCRAM-SHA-256: the file keeps only a salt and <c>SHA-256(ClientKey)</c>, where ClientKey is
/// <c>HMAC(PBKDF2(password, salt), "Client Key")</c>; the joining player proves it knows ClientKey for a fresh random challenge
/// without sending it. Neither the file nor what crosses the tunnel lets anyone log in without the password.
/// </para>
/// The server (host commands: password reset) and the bridge (a new player choosing a password) are separate programs that
/// both change the file, so every read and change happens under a lock file they both respect, and a change is written to a
/// new file that then replaces the old one.
/// </summary>
internal sealed class AccountPasswords
{
    public const int Iterations = 100_000;
    public const int SaltBytes = 16, NonceBytes = 16, KeyBytes = 32;
    public const int MinLength = 6, MaxLength = 64;

    public sealed class Entry
    {
        public string Salt { get; set; } = "";
        public int Iterations { get; set; }
        public string StoredKey { get; set; } = "";
        /// <summary>The host let the next player who joins with this account choose its password (Password reset).</summary>
        public bool Allowed { get; set; }
        public DateTimeOffset Changed { get; set; }
        [JsonIgnore] public bool HasPassword => StoredKey.Length > 0;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly string _path;

    public AccountPasswords(string path) => _path = Path.GetFullPath(path);

    public string FilePath => _path;

    /// <summary>Account names are compared without regard to case, as the saved characters are.</summary>
    public static string Key(string account) => account.Trim().ToLowerInvariant();

    /// <summary>
    /// Reads the file under the lock, lets <paramref name="change"/> look at or change the accounts, and saves them when it says
    /// so. A file that cannot be read is an error (<see cref="InvalidDataException"/>), never an empty list: a damaged file must
    /// not reopen every account to whoever comes first.
    /// </summary>
    public T Update<T>(Func<Dictionary<string, Entry>, (T Result, bool Save)> change)
    {
        using var held = Lock();
        Dictionary<string, Entry> accounts;
        try
        {
            accounts = File.Exists(_path)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_path)) ?? new()
                : new();
        }
        catch (JsonException ex) { throw new InvalidDataException($"{Path.GetFileName(_path)} cannot be read: {ex.Message}", ex); }
        accounts = new(accounts, StringComparer.OrdinalIgnoreCase);
        var (result, save) = change(accounts);
        if (save)
        {
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(accounts, Indented));
            File.Move(temporary, _path, overwrite: true);
        }
        return result;
    }

    public Entry? Find(string account) => Update(a => (a.GetValueOrDefault(Key(account)), false));

    /// <summary>Removes the account's password and lets the next player who joins with it choose one.</summary>
    public bool Reset(string account, DateTimeOffset now) => Update(a =>
    {
        var had = a.TryGetValue(Key(account), out var entry) && entry.HasPassword;
        a[Key(account)] = new Entry { Allowed = true, Changed = now };
        return (had, true);
    });

    /// <summary>
    /// The host sets an account's password (<c>MODAC2.Server --set-password NAME</c>): only a new salt and the stored key made
    /// from it are kept, as for a password a player chose; the password itself is not written anywhere.
    /// </summary>
    public void Set(string account, string password, DateTimeOffset now)
    {
        if (password.Length is < MinLength or > MaxLength) throw new ArgumentException($"A password has {MinLength} to {MaxLength} characters.");
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var storedKey = StoredKeyOf(ClientKey(password, salt, Iterations));
        Update(a =>
        {
            a[Key(account)] = new Entry { Salt = Convert.ToBase64String(salt), Iterations = Iterations, StoredKey = Convert.ToBase64String(storedKey), Changed = now };
            return (true, true);
        });
    }

    /// <summary>Stores a password chosen by a joining player; false when the account was claimed or closed meanwhile.</summary>
    public bool Claim(string account, byte[] salt, int iterations, byte[] storedKey, Func<Entry?, bool> mayClaim, DateTimeOffset now) => Update(a =>
    {
        var existing = a.GetValueOrDefault(Key(account));
        if (existing is { HasPassword: true } || !mayClaim(existing)) return (false, false);
        a[Key(account)] = new Entry { Salt = Convert.ToBase64String(salt), Iterations = iterations, StoredKey = Convert.ToBase64String(storedKey), Changed = now };
        return (true, true);
    });

    /// <summary>
    /// A player changes its own password (account grade 3). <paramref name="provenStoredKey"/> is the stored key the player just proved it knew the
    /// password of: the change is made only while that is still the account's key, so two changes at once, or a Password reset between the proof and the
    /// new key, cannot be overwritten by an old proof. False when the account has no password or it is no longer the one proven.
    /// </summary>
    public bool Replace(string account, byte[] provenStoredKey, byte[] salt, int iterations, byte[] storedKey, DateTimeOffset now) => Update(a =>
    {
        if (!a.TryGetValue(Key(account), out var existing) || !existing.HasPassword) return (false, false);
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(existing.StoredKey), provenStoredKey)) return (false, false);
        a[Key(account)] = new Entry { Salt = Convert.ToBase64String(salt), Iterations = iterations, StoredKey = Convert.ToBase64String(storedKey), Changed = now };
        return (true, true);
    });

    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (attempt < 150) { Thread.Sleep(20); }
        }
    }

    // ---- the proof (both ends of the bridge) ---------------------------------------------------------------------------

    public static byte[] ClientKey(string password, byte[] salt, int iterations)
    {
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, KeyBytes);
        return HMACSHA256.HashData(salted, "Client Key"u8.ToArray());
    }

    public static byte[] StoredKeyOf(byte[] clientKey) => SHA256.HashData(clientKey);

    private static byte[] Signature(byte[] storedKey, string account, byte[] nonce)
    {
        byte[] message = [.. Encoding.UTF8.GetBytes(Key(account)), .. nonce];
        return HMACSHA256.HashData(storedKey, message);
    }

    /// <summary>What the joining player sends for a challenge: ClientKey masked with a signature only the stored key can make.</summary>
    public static byte[] Proof(string password, byte[] salt, int iterations, string account, byte[] nonce)
    {
        var clientKey = ClientKey(password, salt, iterations);
        var signature = Signature(StoredKeyOf(clientKey), account, nonce);
        for (var i = 0; i < clientKey.Length; i++) clientKey[i] ^= signature[i];
        return clientKey;
    }

    public static bool Verify(byte[] storedKey, string account, byte[] nonce, byte[] proof)
    {
        if (proof.Length != KeyBytes || storedKey.Length != KeyBytes) return false;
        var signature = Signature(storedKey, account, nonce);
        var clientKey = new byte[KeyBytes];
        for (var i = 0; i < KeyBytes; i++) clientKey[i] = (byte)(proof[i] ^ signature[i]);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(clientKey), storedKey);
    }
}
