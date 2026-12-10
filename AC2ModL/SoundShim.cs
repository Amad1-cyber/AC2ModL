using System.IO;
using System.Reflection;

namespace AC2ModL;

/// <summary>
/// Gives the Legions client the one library it needs to start its sound.
/// <para>
/// ac2client.exe (build 7160) calls LoadLibraryA("dsound3d.dll") when it starts its sound system, and when that fails it runs
/// with no sound at all, effects and music alike (found with a debugger: the sound driver's Init, ac2client.exe 0x571CB0, takes
/// its failure exit at 0x571D2B). That library was the DirectSound 3D emulation layer that came with DirectX up to Windows XP; Windows
/// Vista and later (Windows 11 included) do not have it, and the game never looks anything up in it, it only keeps the handle.
/// </para>
/// <para>
/// So the launcher carries a library that does nothing (Assets\dsound3d.c.txt), writes it to a folder of its own and puts that folder on
/// the PATH of the game it starts. Nothing is written to the game's folder (Program Files needs administrator rights) or to Windows.
/// A real dsound3d.dll in the game's folder or in Windows is found first and left alone.
/// </para>
/// </summary>
internal static class SoundShim
{
    private const string LibraryName = "dsound3d.dll";

    /// <summary>The folder the stand-in is written to.</summary>
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AC2ModL", "sound");

    /// <summary>
    /// Writes the stand-in (when the game's folder and Windows have no such library) and puts its folder on this process's PATH,
    /// which the game inherits. Returns false, and leaves things as they were, when it cannot; the game then starts without sound.
    /// </summary>
    public static bool Prepare(string gameFolder)
    {
        try
        {
            if (File.Exists(Path.Combine(gameFolder, LibraryName))) return true;
            var system = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            if (!string.IsNullOrEmpty(system) && File.Exists(Path.Combine(system, LibraryName))) return true;

            using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(LibraryName);
            if (source is null) return false;
            Directory.CreateDirectory(Folder);
            var target = Path.Combine(Folder, LibraryName);
            if (!File.Exists(target) || new FileInfo(target).Length != source.Length)
            {
                var temporary = target + ".tmp";
                using (var file = File.Create(temporary)) source.CopyTo(file);
                File.Move(temporary, target, overwrite: true);
            }

            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!path.Split(Path.PathSeparator).Any(p => string.Equals(p.TrimEnd(Path.DirectorySeparatorChar), Folder, StringComparison.OrdinalIgnoreCase)))
                Environment.SetEnvironmentVariable("PATH", Folder + Path.PathSeparator + path);
            return true;
        }
        catch (Exception) { return false; }
    }
}
