// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MODAC2.UI;

/// <summary>
/// The Xbox controller's layout (0.4.70, your "add Xbox controller input USB to play the game with a controller"): which of the
/// game's own keys a state of the controller holds down. The 2002 game reads only the keyboard and the mouse (its DirectInput maps,
/// portal.dat 0x1D000000 "gmDefaultMap", name no controller), so a controller plays it by pressing the keys its default map gives
/// each action. Holding the right bumper (RB) gives the face buttons, the D-pad, Start and Back a second action.
/// </summary>
internal static class ControllerLayout
{
    // XInput's button bits.
    public const ushort DPadUp = 0x0001, DPadDown = 0x0002, DPadLeft = 0x0004, DPadRight = 0x0008, Start = 0x0010, Back = 0x0020,
        LeftStickPress = 0x0040, RightStickPress = 0x0080, LeftBumper = 0x0100, RightBumper = 0x0200,
        A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

    /// <summary>One reading of the controller: its buttons, its triggers (0-255) and its sticks (-32768 to 32767, up positive).</summary>
    public readonly record struct Pad(ushort Buttons, byte LeftTrigger, byte RightTrigger, short LeftX, short LeftY, short RightX, short RightY);

    /// <summary>The game's keys, as DirectInput scan codes (the game's default map: portal.dat 0x1D000000).</summary>
    public const ushort Escape = 0x01, One = 0x02, Five = 0x06, Nine = 0x0A, Zero = 0x0B, Equals = 0x0D, Backspace = 0x0E, Q = 0x10,
        W = 0x11, I = 0x17, KeyA = 0x1E, S = 0x1F, D = 0x20, F = 0x21, Grave = 0x29, Z = 0x2C, C = 0x2E, M = 0x32, Space = 0x39,
        F7 = 0x41, Numpad8 = 0x48, Numpad4 = 0x4B, Numpad5 = 0x4C, Numpad6 = 0x4D, Numpad2 = 0x50;

    /// <summary>How far a stick goes, as a share of the way, before it counts; how far a trigger is pulled.</summary>
    public const double StickDeadZone = 0.35, TriggerPull = 0.30;

    /// <summary>What each part of the controller does, for the launcher's log and the guides.</summary>
    public static readonly string Summary =
        "left stick: walk and turn (W S A D); right stick: the camera (numpad 4 6 8 2); LT / RT: step left / right (Z / C); " +
        "A: jump; B: use the selected thing (F); X: auto-attack (`); Y: nearest foe (Backspace); LB: next foe (=); " +
        "D-pad: shortcuts 1-4 (with RB held: 5-8; RB + X: 9, RB + Y: 0); left stick press: run lock (Q); right stick press: camera " +
        "reset (numpad 5); Back: inventory (I; RB + Back: map, M); Start: Escape (RB + Start: skills, F7).";

    /// <summary>The keys to hold for this reading of the controller.</summary>
    public static HashSet<ushort> Keys(Pad pad)
    {
        var keys = new HashSet<ushort>();
        bool Has(ushort button) => (pad.Buttons & button) != 0;
        static double Share(short value) => Math.Clamp(value / 32767.0, -1, 1);
        var second = Has(RightBumper);
        // The left stick walks (forward, back) and turns; the right stick moves the camera.
        if (Share(pad.LeftY) > StickDeadZone) keys.Add(W); else if (Share(pad.LeftY) < -StickDeadZone) keys.Add(S);
        if (Share(pad.LeftX) < -StickDeadZone) keys.Add(KeyA); else if (Share(pad.LeftX) > StickDeadZone) keys.Add(D);
        if (Share(pad.RightX) < -StickDeadZone) keys.Add(Numpad4); else if (Share(pad.RightX) > StickDeadZone) keys.Add(Numpad6);
        if (Share(pad.RightY) > StickDeadZone) keys.Add(Numpad8); else if (Share(pad.RightY) < -StickDeadZone) keys.Add(Numpad2);
        // The triggers step aside.
        if (pad.LeftTrigger / 255.0 > TriggerPull) keys.Add(Z);
        if (pad.RightTrigger / 255.0 > TriggerPull) keys.Add(C);
        if (Has(A)) keys.Add(Space);
        if (Has(B)) keys.Add(F);
        if (Has(X)) keys.Add(second ? Nine : Grave);
        if (Has(Y)) keys.Add(second ? Zero : Backspace);
        if (Has(LeftBumper)) keys.Add(Equals);
        // The D-pad is the shortcut bar: 1-4, or 5-8 with RB.
        if (Has(DPadUp)) keys.Add((ushort)(One + (second ? 4 : 0)));
        if (Has(DPadRight)) keys.Add((ushort)(One + 1 + (second ? 4 : 0)));
        if (Has(DPadDown)) keys.Add((ushort)(One + 2 + (second ? 4 : 0)));
        if (Has(DPadLeft)) keys.Add((ushort)(One + 3 + (second ? 4 : 0)));
        if (Has(LeftStickPress)) keys.Add(Q);
        if (Has(RightStickPress)) keys.Add(Numpad5);
        if (Has(Start)) keys.Add(second ? F7 : Escape);
        if (Has(Back)) keys.Add(second ? M : I);
        return keys;
    }
}

/// <summary>
/// Plays the game with an Xbox controller (0.4.70): while the game's window (ac2client) is in front, the first controller
/// Windows knows (XInput: by USB or wireless) is read a hundred times a second and the game's own keys are held for it
/// (<see cref="ControllerLayout"/>), as the keyboard would hold them. Nothing is pressed while another window is in front, and every
/// key held is let go as soon as the game loses the front or the controller goes. <c>controller.json</c> beside the program with
/// <c>{ "enabled": false }</c> turns it off.
/// </summary>
internal sealed class ControllerBridge : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread? _thread;
    private int _lastPid = -1; private bool _lastWasGame;

    /// <summary>Raised (on the bridge's own thread) when a controller is found or lost.</summary>
    public event Action<string>? Changed;

    public bool Enabled { get; }

    public ControllerBridge()
    {
        Enabled = ReadEnabled();
        if (!Enabled) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "Xbox controller" };
        _thread.Start();
    }

    private static bool ReadEnabled()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "controller.json");
            if (!File.Exists(path)) return true;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            return !json.RootElement.TryGetProperty("enabled", out var on) || on.ValueKind != JsonValueKind.False;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return true; }
    }

    private void Run()
    {
        var held = new HashSet<ushort>();
        var pad = -1; var nextLook = 0L;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var now = Environment.TickCount64;
                if (pad < 0 && now >= nextLook)
                {
                    nextLook = now + 2000;
                    for (var slot = 0; slot < 4 && pad < 0; slot++)
                        if (XInputGetState(slot, out _) == 0) { pad = slot; Changed?.Invoke($"Xbox controller found: it plays the game while the game's window is in front. {ControllerLayout.Summary}"); }
                }
                var wanted = new HashSet<ushort>();
                if (pad >= 0)
                {
                    if (XInputGetState(pad, out var state) != 0) { pad = -1; Changed?.Invoke("Xbox controller unplugged."); }
                    else if (GameInFront())
                        wanted = ControllerLayout.Keys(new(state.Buttons, state.LeftTrigger, state.RightTrigger, state.LeftX, state.LeftY, state.RightX, state.RightY));
                }
                foreach (var key in held.Except(wanted).ToList()) { Press(key, up: true); held.Remove(key); }
                foreach (var key in wanted.Except(held).ToList()) { Press(key, up: false); held.Add(key); }
                _stop.Token.WaitHandle.WaitOne(pad >= 0 ? 10 : 250);
            }
        }
        catch (DllNotFoundException) { Changed?.Invoke("Xbox controllers cannot be read on this PC (xinput1_4.dll is missing)."); }
        catch (EntryPointNotFoundException) { }
        finally { foreach (var key in held) Press(key, up: true); }
    }

    /// <summary>Whether the window in front is the game's (ac2client.exe, whoever started it).</summary>
    private bool GameInFront()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return false;
        GetWindowThreadProcessId(window, out var pid);
        if (pid == _lastPid) return _lastWasGame;
        _lastPid = pid;
        try { using var process = Process.GetProcessById(pid); _lastWasGame = process.ProcessName.Equals("ac2client", StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { _lastWasGame = false; }
        catch (InvalidOperationException) { _lastWasGame = false; }
        return _lastWasGame;
    }

    /// <summary>A key down or up by its scan code, as the keyboard sends it (the game's DirectInput reads scan codes).</summary>
    private static void Press(ushort scanCode, bool up)
    {
        var input = new Input { Type = 1, Keyboard = new KeyboardInput { Scan = scanCode, Flags = KeyEventScanCode | (up ? KeyEventKeyUp : 0) } };
        SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(500);
        _stop.Dispose();
    }

    private const uint KeyEventKeyUp = 0x0002, KeyEventScanCode = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct GamepadState { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LeftX, LeftY, RightX, RightY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public IntPtr ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr ExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Keyboard; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type; public InputUnion Union;
        public KeyboardInput Keyboard { set => Union.Keyboard = value; }
    }

    [DllImport("xinput1_4.dll")] private static extern int XInputGetState(int user, out GamepadState state);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
