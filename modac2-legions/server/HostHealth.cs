namespace MODAC2.Server;

/// <summary>
/// What a host needs to keep the world running (0.4.44, the 1.0.00 list's "uptime monitoring, storage capacity alerts"):
/// how long the server has been up, and how much room is left on the drive that holds the saved characters and their
/// backups. A warning goes to the server log (and so to the launcher's Activity) at start-up and every ten minutes while
/// space is short; when it is critically short, backups are skipped so the saves themselves keep their room.
/// </summary>
internal static class HostHealth
{
    /// <summary>Below this, a warning: free some space soon.</summary>
    public const long LowSpaceBytes = 1L << 30;

    /// <summary>Below this, backups are skipped (each is a full copy of the saved characters) so the saves keep their room.</summary>
    public const long CriticalSpaceBytes = 200L << 20;

    public static readonly DateTime StartedUtc = DateTime.UtcNow;

    /// <summary>Free bytes on the drive that holds <paramref name="path"/>; null when that cannot be read.</summary>
    public static long? FreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>A warning when <paramref name="free"/> bytes are short for the saves at <paramref name="path"/>, else null.</summary>
    public static string? SpaceWarning(string path, long? free)
    {
        if (free is not { } bytes || bytes >= LowSpaceBytes) return null;
        var drive = Path.GetPathRoot(Path.GetFullPath(path));
        return bytes < CriticalSpaceBytes
            ? $"Storage: only {Megabytes(bytes)} free on {drive}, where the saved characters are. Backups are skipped until space is freed; free space now, or saves may fail."
            : $"Storage: {Megabytes(bytes)} free on {drive}, where the saved characters and their backups are. Free some space soon.";
    }

    public static string Megabytes(long bytes) => bytes >= 10L << 30 ? $"{bytes >> 30} GB" : $"{bytes >> 20} MB";

    /// <summary>"3 d 4 h", "4 h 12 min" or "12 min", from start-up to <paramref name="now"/>.</summary>
    public static string Uptime(DateTime now)
    {
        var up = now - StartedUtc;
        if (up < TimeSpan.Zero) up = TimeSpan.Zero;
        return up.TotalDays >= 1 ? $"{(int)up.TotalDays} d {up.Hours} h" : up.TotalHours >= 1 ? $"{(int)up.TotalHours} h {up.Minutes} min" : $"{(int)up.TotalMinutes} min";
    }
}
