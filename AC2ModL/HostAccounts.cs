using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace AC2ModL;

/// <summary>
/// The passwords of the accounts on the Legions world this PC hosts (accounts.json beside the saved characters), as far as AC2ModL needs them.
/// An account made on this PC before passwords were used has characters but no password, and the online door keeps it closed ("ask the host to
/// use Password reset") so that nobody can take over its characters by joining with its name first. On the host's own PC the person at the
/// keyboard is the host, so AC2ModL can give that account its password; the world's own tool does the writing
/// (<c>MODAC2.Server --set-password NAME</c>, the password in an environment variable, never on a command line), so accounts.json is only ever
/// changed by the engine that reads it, under its own lock.
/// </summary>
internal static class HostAccounts
{
    public const int MinLength = 6, MaxLength = 64; // the engine's limits (AccountPasswords)

    /// <summary>
    /// The names of the characters <paramref name="account"/> has on the world (<paramref name="charactersFile"/>) when it has none of the
    /// passwords it needs (<paramref name="accountsFile"/>) and the host has not opened it for its player to choose one; null when the account
    /// needs nothing from the host: it is new (it chooses its password when it first joins), it has a password, or the files cannot be read now
    /// (the world's own answer decides then).
    /// </summary>
    public static List<string>? NeedsPassword(string charactersFile, string accountsFile, string account)
    {
        account = account.Trim();
        if (account.Length == 0) return null;

        var names = new List<string>();
        try
        {
            if (!File.Exists(charactersFile)) return null;
            using var stream = Open(charactersFile);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var c in document.RootElement.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || Text(c, "Account") is not { Length: > 0 } owner) continue;
                if (owner.Equals(account, StringComparison.OrdinalIgnoreCase) && Text(c, "Name") is { Length: > 0 } name) names.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        if (names.Count == 0) return null;

        try
        {
            if (File.Exists(accountsFile))
            {
                using var stream = Open(accountsFile);
                using var document = JsonDocument.Parse(stream);
                if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
                foreach (var entry in document.RootElement.EnumerateObject())
                {
                    if (!entry.Name.Equals(account, StringComparison.OrdinalIgnoreCase) || entry.Value.ValueKind != JsonValueKind.Object) continue;
                    if (Text(entry.Value, "StoredKey").Length > 0) return null;                                                    // it has a password
                    if (entry.Value.TryGetProperty("Allowed", out var allowed) && allowed.ValueKind == JsonValueKind.True) return null; // the host opened it
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        return names;
    }

    /// <summary>
    /// Gives the account its password on the world (the engine's <c>--set-password</c>, run on the world's own saved-characters folder). Null on
    /// success, otherwise the reason. The world that is running (and its tunnel host) reads accounts.json at each sign-in, so nothing restarts.
    /// </summary>
    public static async Task<string?> SetAsync(string serverExe, string charactersFile, string account, string password, CancellationToken cancel = default)
    {
        account = account.Trim();
        if (password.Length is < MinLength or > MaxLength) return $"A password has {MinLength} to {MaxLength} characters.";
        if (!File.Exists(serverExe)) return $"The world engine is not on this PC ({serverExe}).";

        var info = new ProcessStartInfo(serverExe)
        {
            WorkingDirectory = Path.GetDirectoryName(serverExe)!,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "--set-password", account, "--data", charactersFile },
        };
        info.Environment["ACCOUNT_PASSWORD"] = password; // the engine reads it from here, so it never shows on a command line
        Process? process = null;
        try
        {
            process = Process.Start(info);
            if (process is null) return "The world's password tool did not start.";
            var said = process.StandardOutput.ReadToEndAsync(cancel);
            var failed = process.StandardError.ReadToEndAsync(cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(limit.Token);
            if (process.ExitCode == 0) return null;
            var text = ((await said).Trim() + " " + (await failed).Trim()).Trim();
            return text.Length > 0 ? text : $"The world's password tool stopped with code {process.ExitCode}.";
        }
        catch (OperationCanceledException)
        {
            try { process?.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
            return "The world's password tool did not finish in time.";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return $"Could not run the world's password tool: {ex.Message}";
        }
        finally { process?.Dispose(); }
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string Text(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
