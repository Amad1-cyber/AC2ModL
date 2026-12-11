using System.Diagnostics;
using System.Net.Http;

namespace LegionsServerTool;

/// <summary>
/// Where the tool finds what a world needs: the Legions engine (its own copy in the "server" folder beside the tool, else the one
/// AC2ModL installed), the Legions world data, and cloudflared for a Cloudflare tunnel; and the engine's host commands it runs.
/// </summary>
public static class Engine
{
    /// <summary>The first engine that knows a world's own rules (rules.json) and the players' port open to the internet (--wan).</summary>
    public static readonly Version Needed = new(1, 0, 9, 232);

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Ac2ModLServers => Path.Combine(LocalAppData, "AC2ModL", "servers");

    /// <summary>The engine to run: the tool's own (beside it, in "server"), else AC2ModL's; null when there is none.</summary>
    public static string? Exe()
    {
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "server", "MODAC2.Server.exe"),
                     Path.Combine(Ac2ModLServers, "modac2-legions", "build", "server", "MODAC2.Server.exe") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public static Version? VersionOf(string exe) =>
        Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out var version) ? version : null;

    /// <summary>Why the engine cannot host a world with rules here, or null when it can.</summary>
    public static string? Problem(string? exe)
    {
        if (exe is null) return "No Legions engine was found. Keep the tool's \"server\" folder beside it, or install the world engine with AC2ModL (Settings).";
        if (VersionOf(exe) is not { } version || version < Needed)
            return $"The Legions engine at {exe} is {VersionOf(exe)?.ToString() ?? "of an unknown version"}; worlds with their own rules need {Needed} or later. Update it with AC2ModL (UPDATE WORLD) or use the tool's own.";
        return null;
    }

    /// <summary>The world data AC2ModL prepared from the Legions client (the usual source), when there is one.</summary>
    public static string? Ac2ModLWorldData()
    {
        var dats = Path.Combine(Ac2ModLServers, "legions-world", "dats");
        return LooksLikeWorldData(dats) ? dats : null;
    }

    public static bool LooksLikeWorldData(string folder) =>
        folder.Length > 0 && File.Exists(Path.Combine(folder, "portal.dat")) && File.Exists(Path.Combine(folder, "cell_1.dat"));

    /// <summary>The World Craft 3 world AC2ModL keeps (the one World Craft 3 opens), when it has edits.</summary>
    public static string? Ac2ModLWorldCraft()
    {
        var file = Path.Combine(Ac2ModLServers, "legions-world", "world-craft.json");
        return File.Exists(file) ? file : null;
    }

    /// <summary>cloudflared: the tool's own download, AC2ModL's, or one MOD-AC2S keeps; null when this PC has none.</summary>
    public static string? Cloudflared()
    {
        foreach (var candidate in new[] { OwnCloudflared, Path.Combine(Ac2ModLServers, "legions-tunnel", "cloudflared.exe") })
            if (File.Exists(candidate)) return candidate;
        var folder = Path.Combine(LocalAppData, "MOD-AC2S", "cloudflared");
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "cloudflared.exe", SearchOption.AllDirectories).OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            : null;
    }

    public static string OwnCloudflared => Path.Combine(ProfileStore.Root, "cloudflared.exe");

    /// <summary>Downloads Cloudflare's own cloudflared.exe (its latest Windows release) for the tool. Null when done, else why not.</summary>
    public static async Task<string?> DownloadCloudflaredAsync(IProgress<string> progress, CancellationToken cancel)
    {
        const string url = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LegionsServerTool");
            progress.Report("Downloading cloudflared from Cloudflare's release on GitHub…");
            var bytes = await http.GetByteArrayAsync(url, cancel);
            if (bytes.Length < 1_000_000 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z') return "The download was not a Windows program. Try again later.";
            Directory.CreateDirectory(ProfileStore.Root);
            var temporary = OwnCloudflared + ".download";
            await File.WriteAllBytesAsync(temporary, bytes, cancel);
            File.Move(temporary, OwnCloudflared, overwrite: true);
            progress.Report($"cloudflared is ready ({bytes.Length / 1048576.0:0.0} MB): {OwnCloudflared}");
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    /// <summary>
    /// Gives an account its PIN code on a world (making the account when it has none), with the engine's own host command:
    /// <c>--set-password NAME --data characters.json [--admin]</c>, the PIN in ACCOUNT_PASSWORD (never on the command line).
    /// Null when done, else why not.
    /// </summary>
    public static async Task<string?> SetPinAsync(string exe, string charactersFile, string account, string pin, bool admin)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var argument in new[] { "--set-password", account, "--data", charactersFile }) start.ArgumentList.Add(argument);
        if (admin) start.ArgumentList.Add("--admin");
        start.Environment["ACCOUNT_PASSWORD"] = pin;
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode == 0) return null;
        var said = (errors + "\n" + output).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
        return $"The engine could not set the PIN code (exit {process.ExitCode}). {said}".Trim();
    }
}
