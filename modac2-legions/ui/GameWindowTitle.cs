using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MODAC2.UI;

/// <summary>
/// Labels the launched game's window, including windows created after the configuration dialog. With the server the game
/// connects to (0.4.55, your "let the app show what server it connects to: www.mod-ac2.net, for the game"), the caption ends
/// with it: "... | Kingsland | www.mod-ac2.net".
/// </summary>
internal static class GameWindowTitle
{
    /// <summary>
    /// Starts the game at above-normal priority (5 December 2026, your "solve the non responsive mode it goes on, then restores": the
    /// game's window went "Not Responding" for moments and came back). The 2002 game draws, loads and reads its network on one thread,
    /// so anything else keeping the PC's processors busy (here a test suite and builds beside it; elsewhere a scan or a sync) could
    /// leave that thread waiting long enough for Windows to call the window hung. Above normal, not high: the rest of the PC (a world
    /// hosted on it among them) still gets its turn.
    /// </summary>
    internal static void RaisePriority(Process game)
    {
        try { if (!game.HasExited) game.PriorityClass = ProcessPriorityClass.AboveNormal; }
        catch (Exception) { /* not permitted on this PC: the game keeps normal priority */ }
    }

    internal static string Format(string version, string build, string world, string? server = null) =>
        $"Asheron's Call 2  |  MOD-AC2 {version} · Build {build}  |  {world}" + (string.IsNullOrEmpty(server) ? "" : $"  |  {server}");

    /// <param name="live">Something that changes while the game runs (the connection's latency, Networking grade 3): added to the caption's end, read every second.</param>
    public static void Track(Process game, string version, string build, string world, string? server = null, Func<string>? live = null)
    {
        var fixedTitle = Format(version, build, world, server);
        // Own a separate handle: callers may dispose their Process object as soon as the game starts.
        var id = game.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                using var process = Process.GetProcessById(id);
                while (!process.HasExited)
                {
                    var title = live?.Invoke() is { Length: > 0 } extra ? fixedTitle + "  |  " + extra : fixedTitle;
                    EnumWindows((window, parameter) =>
                    {
                        GetWindowThreadProcessId(window, out var owner);
                        if (owner != id) return true;
                        var current = Read(window);
                        if (current.StartsWith("Asheron's Call 2", StringComparison.OrdinalIgnoreCase) && current != title)
                            SendMessageTimeout(window, 0x000C, IntPtr.Zero, title, 0x0002, 500, out _);
                        return true;
                    }, IntPtr.Zero);
                    await Task.Delay(1000).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
    }

    internal static string Read(IntPtr window)
    {
        var text = new StringBuilder(512); GetWindowText(window, text, text.Capacity); return text.ToString();
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr parameter, string text,
        uint flags, uint timeout, out UIntPtr result);
}
