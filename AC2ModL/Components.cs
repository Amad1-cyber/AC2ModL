using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AC2ModL;

internal enum ComponentStatus { Ok, Missing, Optional }

/// <summary>One thing AC2ModL needs, and whether this PC has it. <see cref="Action"/> is the button's text when AC2ModL can fetch or build it; <see cref="Tip"/> is the full detail (a path) for the tooltip.</summary>
internal sealed record ComponentState(string Key, string Name, string Detail, ComponentStatus Status, string? Action, string? Tip = null);

/// <summary>
/// Everything needed to play and to host Legions, checked in one place (the SETUP tab), with the parts AC2ModL can fetch for you:
/// <list type="bullet">
/// <item>the Legions client (your own install; it is never downloaded or published here),</item>
/// <item>the .NET 10 Desktop Runtime (it is running this window, so it is there),</item>
/// <item>the Legions world engine (from the site, when the host publishes it) and its data (linked from your client's .dat files),</item>
/// <item>cloudflared (Cloudflare's own program, downloaded from its official release),</item>
/// <item>the tunnel to www.mod-ac2.net (only the site's owner sets that up) and whether the site's world is up.</item>
/// </list>
/// </summary>
internal static class Components
{
    public const string ClientKey = "client", EngineKey = "engine", DataKey = "data", CloudflaredKey = "cloudflared";

    public static List<ComponentState> Inspect(string clientFolder, UpdateInfo? site, bool? siteOnline, int? sitePlayers)
    {
        var list = new List<ComponentState>();

        var clientProblem = GameInstall.Check(clientFolder);
        list.Add(clientProblem is null
            ? new(ClientKey, "Asheron's Call 2: Legions client", $"client {GameInstall.ClientVersion(clientFolder) ?? "found"}", ComponentStatus.Ok, null, clientFolder)
            : new(ClientKey, "Asheron's Call 2: Legions client", clientProblem + " Install your copy of Legions (client 2.0.20.7160); it is not downloaded here.", ComponentStatus.Missing, "CHOOSE FOLDER"));

        list.Add(new("runtime", ".NET 10 Desktop Runtime", $"running on .NET {Environment.Version}", ComponentStatus.Ok, null));

        list.Add(new("site", "Legions world at www.mod-ac2.net", siteOnline switch
        {
            true => sitePlayers is { } n ? $"online  ·  {n} in the world" : "online",
            false => "the site answers, but the host PC is not serving the world right now",
            _ => "not reachable yet (the site has no Legions world up, or this PC has no connection)",
        }, siteOnline == true ? ComponentStatus.Ok : ComponentStatus.Optional, null));

        var engine = File.Exists(LocalWorld.ServerExe);
        var installed = engine ? LocalWorld.EngineVersion() : null;
        list.Add(engine
            ? EngineUpdate(site) is { } newer
                ? new(EngineKey, "Legions world engine (play on this PC, host online)",
                      $"installed {EngineText(installed)}  ·  {EngineText(newer.Version)} is ready ({GameInstall.FormatSize(newer.Size)} from www.mod-ac2.net); stop the world first",
                      ComponentStatus.Ok, "UPDATE", LocalWorld.EngineFolder)
                : new(EngineKey, "Legions world engine (play on this PC, host online)", installed is null ? "installed" : $"installed {EngineText(installed)}", ComponentStatus.Ok, null, LocalWorld.EngineFolder)
            : new(EngineKey, "Legions world engine (play on this PC, host online)",
                  site?.Engine is { } file ? $"not installed  ·  {GameInstall.FormatSize(file.Size)} from www.mod-ac2.net" : "not installed  ·  the site does not offer it; playing online does not need it",
                  ComponentStatus.Optional, site?.Engine is null ? null : "DOWNLOAD"));

        var missingData = LocalWorld.DataFiles.Where(n => !File.Exists(Path.Combine(LocalWorld.Dats, n))).ToList();
        list.Add(missingData.Count == 0
            ? new(DataKey, "Legions world data (from your client)", "ready", ComponentStatus.Ok, null, LocalWorld.Dats)
            : new(DataKey, "Legions world data (from your client)",
                  engine && clientProblem is null ? $"missing {string.Join(", ", missingData)}  ·  linked from your client's .dat files (never published)" : "needs the engine and the client first",
                  ComponentStatus.Optional, engine && clientProblem is null ? "BUILD" : null));

        var cloudflared = LocalWorld.Cloudflared();
        list.Add(cloudflared is not null
            ? new(CloudflaredKey, "cloudflared (the tunnel program, only to host online)", "installed", ComponentStatus.Ok, null, cloudflared)
            : new(CloudflaredKey, "cloudflared (the tunnel program, only to host online)", "not on this PC  ·  Cloudflare's own program, from its official release", ComponentStatus.Optional, "DOWNLOAD"));

        list.Add(File.Exists(LocalWorld.TunnelConfig)
            ? new("tunnel", "Tunnel to www.mod-ac2.net (only to host the world)", "set up on this PC", ComponentStatus.Ok, null, LocalWorld.TunnelConfig)
            : new("tunnel", "Tunnel to www.mod-ac2.net (only to host the world)", "not set up  ·  players do not need it; the site's owner sets it up once (setup-legions-tunnel.ps1)", ComponentStatus.Optional, null));
        return list;
    }

    /// <summary>
    /// The engine the site offers, when one is installed here and the site's is newer (version first, then the build count); otherwise null.
    /// An installed engine that does not say its version counts as older, so it can always be brought up to date.
    /// </summary>
    public static SiteFile? EngineUpdate(UpdateInfo? site)
    {
        if (site?.Engine is not { } offered || !File.Exists(LocalWorld.ServerExe)) return null;
        if (!Version.TryParse(offered.Version, out var latest) || latest.Revision < 0) return null; // the app's own version stands in when the manifest names none
        return LocalWorld.EngineVersion() is { } current && latest <= current ? null : offered;
    }

    /// <summary>"v1.0.9 · build 223" from "1.0.9.223".</summary>
    public static string EngineText(string? version) => Version.TryParse(version, out var parsed) ? EngineText(parsed) : version ?? "";

    private static string EngineText(Version? version) =>
        version is null ? "" : version.Revision >= 0 ? $"v{version.ToString(3)} · build {version.Revision}" : $"v{version}";

    // ---------------------------------------------------------------- cloudflared

    /// <summary>Downloads Cloudflare's cloudflared.exe (the latest official Windows release) to AC2ModL's tunnel folder.</summary>
    public static async Task<string?> InstallCloudflaredAsync(IProgress<(long Done, long Total)> progress, CancellationToken cancel)
    {
        var releases = await Downloader.GetTextAsync("https://api.github.com/repos/cloudflare/cloudflared/releases/latest", cancel);
        if (releases is null) return "Could not ask GitHub for the latest cloudflared release. Check the connection and try again.";
        string url; long size; string? sha = null;
        try
        {
            using var document = JsonDocument.Parse(releases);
            var asset = document.RootElement.GetProperty("assets").EnumerateArray()
                .First(a => a.GetProperty("name").GetString() == "cloudflared-windows-amd64.exe");
            url = asset.GetProperty("browser_download_url").GetString()!;
            size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            if (asset.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.Ordinal)) sha = digest[7..];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        { return "GitHub's release list has no Windows cloudflared in it."; }
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)) return "The release points somewhere unexpected, so it was not downloaded.";

        Directory.CreateDirectory(LocalWorld.TunnelFolder);
        return await Downloader.GetFileAsync(url, LocalWorld.OwnCloudflared, sha, size, progress, cancel);
    }

    // ---------------------------------------------------------------- the engine

    /// <summary>Downloads the engine zip the site offers and unpacks it into the engine folder. The world must not be running.</summary>
    public static async Task<string?> InstallEngineAsync(SiteFile engine, IProgress<(long Done, long Total)> progress, CancellationToken cancel)
    {
        if (LocalWorld.Running() is not null || LocalWorld.TunnelHostProcess() is not null) return "Stop the world first (the engine's files are in use).";
        var zip = Path.Combine(Path.GetTempPath(), "AC2ModL-update", "legions-world-engine.zip");
        if (await Downloader.GetFileAsync(engine.Url, zip, engine.Sha256, engine.Size, progress, cancel) is { } failed) return failed;
        try
        {
            Directory.CreateDirectory(LocalWorld.EngineFolder);
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, LocalWorld.EngineFolder, overwriteFiles: true), cancel);
            File.Delete(zip);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { return $"Could not unpack the engine: {ex.Message}"; }
        return File.Exists(LocalWorld.ServerExe) ? null : "The engine zip did not contain MODAC2.Server.exe.";
    }

    // ---------------------------------------------------------------- the data

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr securityAttributes);

    /// <summary>
    /// Gives the world the three .dat files it serves from, taken from the Legions client's folder: a hard link when both are on the same disk (no
    /// extra 1.8 GB), otherwise a copy. The files are the player's own; they are never uploaded or published.
    /// </summary>
    public static Task<string?> BuildWorldDataAsync(string clientFolder, IProgress<string> say, CancellationToken cancel) => Task.Run<string?>(() =>
    {
        if (GameInstall.Check(clientFolder) is { } problem) return problem;
        try
        {
            Directory.CreateDirectory(LocalWorld.Dats);
            foreach (var name in LocalWorld.DataFiles)
            {
                cancel.ThrowIfCancellationRequested();
                var source = Path.Combine(clientFolder, name);
                var target = Path.Combine(LocalWorld.Dats, name);
                if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length) { say.Report($"{name} is already in place."); continue; }
                if (File.Exists(target)) File.Delete(target);
                if (CreateHardLink(target, source, IntPtr.Zero)) { say.Report($"Linked {name} from the client (no extra space used)."); continue; }
                say.Report($"Copying {name} ({GameInstall.FormatSize(new FileInfo(source).Length)})…");
                File.Copy(source, target);
            }
            return null;
        }
        catch (OperationCanceledException) { return "Cancelled."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return $"Could not prepare the world's data: {ex.Message}"; }
    });
}
