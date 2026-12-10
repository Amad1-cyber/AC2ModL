using System.Diagnostics;
using System.IO;

namespace AC2ModL;

/// <summary>The installed Asheron's Call 2: Legions folder and the files this launcher relies on.</summary>
internal static class GameInstall
{
    public const string DefaultFolder = @"C:\Program Files (x86)\Turbine\Asheron's Call 2 - Legions";
    public const string ClientExe = "ac2client.exe";

    /// <summary>Files the game cannot start without, then files that are normally there but not essential.</summary>
    private static readonly (string Name, bool Required)[] Files =
    [
        (ClientExe, true), ("portal.dat", true), ("cell_1.dat", true), ("local_English.dat", true),
        ("cell_2.dat", false), ("highres.dat", false),
    ];

    public sealed record FileState(string Name, bool Required, bool Present, long Length);

    public static List<FileState> Inspect(string folder)
    {
        var result = new List<FileState>();
        foreach (var (name, required) in Files)
        {
            var info = folder.Length > 0 ? new FileInfo(Path.Combine(folder, name)) : null;
            var present = info is { Exists: true };
            result.Add(new FileState(name, required, present, present ? info!.Length : 0));
        }
        return result;
    }

    /// <summary>Null when the folder holds a runnable game, else what is wrong.</summary>
    public static string? Check(string folder)
    {
        if (folder.Length == 0 || !Directory.Exists(folder)) return "Choose the folder Asheron's Call 2: Legions is installed in.";
        var missing = Inspect(folder).Where(f => f.Required && !f.Present).Select(f => f.Name).ToList();
        return missing.Count == 0 ? null : $"That folder has no {string.Join(", ", missing)}.";
    }

    public static string? ClientVersion(string folder)
    {
        try
        {
            var path = Path.Combine(folder, ClientExe);
            return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : null;
        }
        catch (Exception) { return null; }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };
}
