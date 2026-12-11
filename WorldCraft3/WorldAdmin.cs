using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WorldCraft3;

/// <summary>
/// A world's own editor registry (World Craft 3, from World Craft 1: "a new password can be made and account for the server of their own creation
/// registry"): the first opening of a world registers its admin account and password; every later opening asks for
/// them. Kept beside the world's World Craft document as world-admin.json, the password only as a salted, slow PBKDF2-SHA256 hash.
/// </summary>
internal sealed class WorldAdmin
{
    private const int Iterations = 310_000;
    private sealed record Stored(string Account, string Salt, string Hash, int Iterations, DateTime Registered);
    private readonly string _path;

    /// <param name="craftFile">The world's World Craft document; the registry is kept beside it.</param>
    public WorldAdmin(string craftFile) => _path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(craftFile))!, "world-admin.json");

    public bool Registered => File.Exists(_path);

    /// <summary>The registered account's name, or null.</summary>
    public string? Account => Read()?.Account;

    /// <summary>Null when the account and password can be registered; otherwise why not.</summary>
    public static string? Check(string account, string password, string again)
    {
        account = account.Trim();
        if (account.Length is < 3 or > 32 || !account.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_'))
            return "The account name is 3 to 32 letters, digits, spaces, hyphens or underscores.";
        if (password.Length is < 8 or > 64) return "The password is 8 to 64 characters.";
        if (password.Equals(account, StringComparison.OrdinalIgnoreCase)) return "The password must not be the account name.";
        if (password != again) return "The two passwords differ.";
        return null;
    }

    public void Register(string account, string password)
    {
        if (Check(account, password, password) is { } problem) throw new ArgumentException(problem);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(new Stored(account.Trim(), Convert.ToBase64String(salt), Convert.ToBase64String(hash), Iterations, DateTime.UtcNow),
            new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool Verify(string account, string password)
    {
        if (Read() is not { Iterations: >= 1000 } stored) return false;
        try
        {
            var hash = Convert.FromBase64String(stored.Hash);
            var same = CryptographicOperations.FixedTimeEquals(
                Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(stored.Salt), stored.Iterations, HashAlgorithmName.SHA256, hash.Length), hash);
            return same & CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored.Account.ToLowerInvariant()), Encoding.UTF8.GetBytes(account.Trim().ToLowerInvariant()));
        }
        catch (FormatException) { return false; }
    }

    private Stored? Read()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path)) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
