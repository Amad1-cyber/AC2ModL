using System.Reflection;

namespace AC2ModL;

/// <summary>
/// The launcher's own version and build number. The version is the <c>Version</c> in AC2ModL.csproj; the build count is
/// <c>build.number</c>, which publish.ps1 raises by one for every build. Both are compiled into the exe (its Properties &gt; Details
/// tab) and shown in the window, and publish.ps1 names the desktop shortcut after them.
/// </summary>
internal static class AppInfo
{
    /// <summary>Major.minor.patch, e.g. "1.1.0".</summary>
    public static string Version { get; }

    /// <summary>The build count, e.g. 7.</summary>
    public static int Build { get; }

    /// <summary>"v1.1.0 · build 7"</summary>
    public static string Short => $"v{Version} · build {Build}";

    /// <summary>"AC2ModL v1.1.0 (build 7)", the window title.</summary>
    public static string Full => $"AC2ModL v{Version} (build {Build})";

    static AppInfo()
    {
        var assembly = Assembly.GetExecutingAssembly();
        // InformationalVersion is "1.1.0+build.7" (the csproj sets it); the build count is also the FileVersion's fourth part.
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = info.IndexOf('+');
        Version = plus >= 0 ? info[..plus] : info.Length > 0 ? info : assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        Build = System.Version.TryParse(fileVersion, out var parsed) ? Math.Max(parsed.Revision, 0) : 0;
    }
}
