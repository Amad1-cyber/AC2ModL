using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AC2ModL;

/// <summary>A file the site offers: where it is, how big, and its SHA-256 (the launcher refuses a download that does not match).</summary>
internal sealed record SiteFile(string Url, long Size, string Sha256, string Version, DateTimeOffset? PublishedAt = null);

/// <summary>What www.mod-ac2.net/legions/update.json says is the newest AC2ModL (and, when the host offers it, the Legions world engine).</summary>
internal sealed record UpdateInfo(string Version, int Build, string Released, string[] Notes, SiteFile App, SiteFile? Engine)
{
    /// <summary>"v1.4.0 · build 7"</summary>
    public string Short => $"v{Version} · build {Build}";
}

/// <summary>
/// Looks for a newer AC2ModL on the site and installs it. The site publishes <c>update.json</c> next to the download; the launcher compares
/// its version and build with its own, and when the site's is newer the window offers a DOWNLOAD UPDATE button. The new exe is downloaded
/// over HTTPS, checked against the manifest's SHA-256, and put in place of the running one (a running exe can be renamed, so the old
/// one is kept as AC2ModL.exe.old... until the next start). Nothing is installed without the person pressing the button.
/// </summary>
internal static class UpdateCheck
{
    public const string ManifestUrl = "https://www.mod-ac2.net/legions/update.json";

    /// <summary>The site's manifest, or null when the site has none (yet), cannot be reached, or says something unreadable.</summary>
    public static async Task<UpdateInfo?> FetchAsync(CancellationToken cancel = default)
    {
        var text = await Downloader.GetTextAsync(ManifestUrl, cancel);
        return text is null ? null : Parse(text, new Uri(ManifestUrl));
    }

    public static UpdateInfo? Parse(string json, Uri manifest)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var version = root.GetProperty("version").GetString() ?? "";
            if (!Version.TryParse(version, out _)) return null;
            var build = root.TryGetProperty("build", out var b) && b.TryGetInt32(out var n) ? n : 0;
            var released = ReadText(root, "released") ?? ReadText(root, "published") ?? "";
            var notes = root.TryGetProperty("notes", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : [];
            var app = ReadFile(root, manifest, version);
            if (app is null) return null;
            SiteFile? engine = root.TryGetProperty("engine", out var e) && e.ValueKind == JsonValueKind.Object ? ReadFile(e, manifest, version) : null;
            return new UpdateInfo(version, build, released, notes, app, engine);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException) { return null; }
    }

    private static SiteFile? ReadFile(JsonElement element, Uri manifest, string fallbackVersion)
    {
        if (!element.TryGetProperty("url", out var u) || u.GetString() is not { Length: > 0 } url) return null;
        var absolute = new Uri(manifest, url); // "url" may be relative to the manifest
        // Only the site's own downloads: a manifest cannot send the launcher somewhere else.
        if (absolute.Scheme != Uri.UriSchemeHttps || !absolute.Host.Equals(manifest.Host, StringComparison.OrdinalIgnoreCase)) return null;
        var size = element.TryGetProperty("size", out var s) && s.TryGetInt64(out var length) ? length : 0;
        var sha = element.TryGetProperty("sha256", out var h) ? h.GetString() ?? "" : "";
        if (sha.Length != 64) return null; // a download without a checksum is not offered
        var version = element.TryGetProperty("version", out var v) ? v.GetString() ?? fallbackVersion : fallbackVersion;
        var stamp = ReadText(element, "publishedAt");
        var published = stamp?.Contains('T') == true && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : (DateTimeOffset?)null;
        return new SiteFile(absolute.ToString(), size, sha, version, published);
    }

    private static string? ReadText(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Whether the site's AC2ModL is newer than this one (version first, then the build count).</summary>
    public static bool IsNewer(UpdateInfo info) => IsNewer(info.Version, info.Build, AppInfo.Version, AppInfo.Build);

    public static bool IsNewer(string version, int build, string currentVersion, int currentBuild)
    {
        if (!Version.TryParse(version, out var latest) || !Version.TryParse(currentVersion, out var current)) return false;
        var byVersion = latest.CompareTo(current);
        return byVersion > 0 || byVersion == 0 && build > currentBuild;
    }

    private static string DownloadFolder => Path.Combine(Path.GetTempPath(), "AC2ModL-update");

    /// <summary>The exe this launcher is running from.</summary>
    private static string? OwnExe => Environment.ProcessPath is { } p && Path.GetFileName(p).Equals("AC2ModL.exe", StringComparison.OrdinalIgnoreCase) ? p : null;

    /// <summary>Removes the old exes a previous update left beside this one (they could not be deleted while they ran).</summary>
    public static void CleanUp()
    {
        try
        {
            if (OwnExe is { } exe && Path.GetDirectoryName(exe) is { } folder)
                foreach (var old in Directory.GetFiles(folder, "AC2ModL.exe.old*")) { try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            if (Directory.Exists(DownloadFolder)) Directory.Delete(DownloadFolder, recursive: true);
        }
        catch (Exception) { /* leftovers are harmless */ }
    }

    /// <summary>
    /// Downloads the new exe and puts it where the running one is. Returns null on success (the launcher then offers to restart), otherwise what
    /// went wrong; when the exe cannot be replaced in place (a folder that needs administrator rights) the downloaded file's place is named.
    /// </summary>
    public static async Task<string?> InstallAsync(UpdateInfo info, IProgress<(long Done, long Total)> progress, CancellationToken cancel)
    {
        var own = OwnExe;
        if (own is null) return "This copy was not started as AC2ModL.exe, so it cannot replace itself. Download the new one from www.mod-ac2.net/legions.";

        var fresh = Path.Combine(DownloadFolder, "AC2ModL.exe");
        if (await Downloader.GetFileAsync(info.App.Url, fresh, info.App.Sha256, info.App.Size, progress, cancel) is { } failed) return failed;

        // A last look at what was downloaded: it must be a program, and it must be the version the manifest promised.
        try
        {
            var downloaded = FileVersionInfo.GetVersionInfo(fresh);
            if (downloaded.FileVersion != $"{info.Version}.{info.Build}")
                return $"The download is not AC2ModL {info.Version} (it says {downloaded.FileVersion ?? "nothing"}), so it was not installed.";
        }
        catch (Exception ex) { return $"The download could not be read: {ex.Message}"; }

        var aside = own + ".old" + Guid.NewGuid().ToString("N")[..6];
        try
        {
            File.Move(own, aside);          // a running exe can be renamed, not overwritten
            try { File.Move(fresh, own); }
            catch { File.Move(aside, own); throw; } // put the old one back if the new one cannot take its place
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The new AC2ModL is downloaded ({fresh}) but could not replace {own}: {ex.Message} Copy it over by hand, or move AC2ModL to a folder you can write to.";
        }
        return null;
    }

    /// <summary>Starts the (new) exe and lets the caller close this one.</summary>
    public static bool Restart()
    {
        if (OwnExe is not { } own) return false;
        try { Process.Start(new ProcessStartInfo(own) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(own)! })?.Dispose(); return true; }
        catch (Exception) { return false; }
    }
}
