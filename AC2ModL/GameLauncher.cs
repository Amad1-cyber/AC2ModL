using System.Diagnostics;
using System.IO;

namespace AC2ModL;

/// <summary>Starts the installed Legions client pointed straight at a server.</summary>
internal static class GameLauncher
{
    /// <summary>
    /// The client's own launcher template (ac2l.ini) is
    /// <c>--host %1 --port %2 --gunserver %3 --gunport %4 --account %5 --user %6 --gunticket --rodat off</c>.
    /// A private server has no GUN (login) server, so only the endpoint and account are passed.
    /// <c>--rodat on</c> opens the .dat files read-only, which keeps the game working from Program Files without administrator rights.
    /// </summary>
    public static string BuildArguments(string host, string port, string account, bool readOnlyDat) =>
        $"--host {host} --port {port} --account {account} --rodat {(readOnlyDat ? "on" : "off")}";

    public static string Preview(string folder, string host, string port, string account, bool readOnlyDat) =>
        $"\"{Path.Combine(folder, GameInstall.ClientExe)}\" {BuildArguments(host, port, account, readOnlyDat)}";

    /// <remarks>Callers pass values that already passed <see cref="Validation"/>, so none can contain a space or a quote.</remarks>
    public static Process Start(string folder, string host, int port, string account, bool readOnlyDat)
    {
        SoundShim.Prepare(folder); // without it the game finds no dsound3d.dll on Windows Vista and later and plays no sound
        var info = new ProcessStartInfo(Path.Combine(folder, GameInstall.ClientExe))
        {
            WorkingDirectory = folder,
            Arguments = BuildArguments(host, port.ToString(), account, readOnlyDat),
            UseShellExecute = true, // lets Windows raise its own prompt if the client asks for elevation
        };
        return Process.Start(info) ?? throw new InvalidOperationException("Windows did not start the game.");
    }
}
