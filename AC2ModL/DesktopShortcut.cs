using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AC2ModL;

/// <summary>
/// Keeps the desktop shortcut in step with the version: publish.ps1 names it "AC2ModL v1.7.0 Build 10.lnk", and after DOWNLOAD UPDATE has put a
/// newer exe in place the shortcut would still carry the old numbers. At start, a desktop shortcut that points at this exe and is named
/// that way is renamed (and its tooltip rewritten) for the version now running. A shortcut the person named themselves is left alone.
/// </summary>
internal static class DesktopShortcut
{
    private static readonly Regex Versioned = new(@"^AC2ModL v\d+(\.\d+)* Build \d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"AC2ModL v1.7.0 Build 10"</summary>
    public static string Name => $"AC2ModL v{AppInfo.Version} Build {AppInfo.Build}";

    /// <summary>The shortcut's new name when one was renamed, otherwise null. Never throws: a shortcut is a convenience.</summary>
    public static string? Refresh()
    {
        object? shell = null;
        try
        {
            if (Environment.ProcessPath is not { } exe || !Path.GetFileName(exe).Equals("AC2ModL.exe", StringComparison.OrdinalIgnoreCase)) return null;
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (desktop.Length == 0 || !Directory.Exists(desktop)) return null;
            var stale = Directory.GetFiles(desktop, "AC2ModL v*.lnk")
                .Where(p => Versioned.IsMatch(Path.GetFileNameWithoutExtension(p)) &&
                            !Path.GetFileNameWithoutExtension(p).Equals(Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (stale.Count == 0) return null;

            // Windows' own shortcut reader (the one publish.ps1 uses), asked by name so nothing extra ships with AC2ModL.
            if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return null;
            shell = Activator.CreateInstance(type);
            if (shell is null) return null;

            string? renamed = null;
            var wanted = Path.Combine(desktop, Name + ".lnk");
            foreach (var path in stale)
            {
                var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [path]);
                if (link is null) continue;
                try
                {
                    var target = link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
                    if (!string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) continue; // another copy's shortcut
                    if (File.Exists(wanted)) { File.Delete(path); continue; }                    // the new one is already there
                    link.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, link,
                        [$"AC2ModL v{AppInfo.Version} (build {AppInfo.Build}) - Asheron's Call 2: Legions server launcher"]);
                    link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                    File.Move(path, wanted);
                    renamed = Name;
                }
                finally { if (Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link); }
            }
            return renamed;
        }
        catch (Exception) { return null; }
        finally
        {
            try { if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); } catch (Exception) { }
        }
    }
}
