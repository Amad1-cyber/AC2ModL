namespace MODAC2.Server;

/// <summary>
/// The game's window and HUD layout, kept with the character. At every login (in growing pieces, as its windows are set up)
/// and whenever a window opens, closes or moves, the 2002 game uploads its layout, UISaveLocations (native 0x6F), with WM_Player's
/// request 0x8212000E: <c>[5][1][stamp][0x44000100][0][0xFFFF006F]</c>, the table, <c>[0]</c>. The table is
/// <c>[0x02000000 | layouts]</c>, then per layout its key and <c>[0x02000000 | windows]</c>, then per window its key and five words
/// (four position values, then 1 when it is open), each table in the order of its 47 buckets (key % 47). The game reads the same
/// table back from the options profile (native 0x9B, bit 0x10: ac2client.exe 0x594DFA, kept at +0x38), so the server returns
/// it at the next login and the HUD comes back as the player left it.
/// </summary>
internal static class UiLayout
{
    private const int MaxLayouts = 16, MaxWindows = 256;

    /// <summary>
    /// The game's Compass, its radar in the top right of the screen (the tutorial's "There is a Compass in the top right of your
    /// screen"): the window the real game opens first at a login, with the chat bar (Wire.LayoutUploadFirst). Once closed (the
    /// game's Radar key, or its close button) the saved layout kept it closed at every login after, so since 0.4.59 (your "fix
    /// compass to show also") it is returned open unless the character turned it off with <c>@compass off</c>.
    /// </summary>
    public const uint CompassWindow = 0x6433C3C7;

    /// <summary>The windows and places of a played character's layout, for MODAC2_DIAG_OPEN_WINDOWS.</summary>
    private static readonly (uint Window, uint[] Words)[] DiagWindows =
    [
        (2690411413, [3204153344, 3202744320, 1057079296, 3209363456]), (2688838549, [3212845056, 1061180758, 3199041536, 1052551850]),
        (2689362837, [1051295744, 3178233856, 1065238528, 3199948118]), (2691984277, [3212845056, 1018516821, 3199041536, 3197151915]),
        (2700579529, [1049198592, 1056221866, 1059602432, 3173340501]),
    ];

    /// <summary>Reads an upload's request body; null when it is not a well-formed layout.</summary>
    public static Dictionary<uint, Dictionary<uint, uint[]>>? Read(byte[] body)
    {
        if (body.Length % 4 != 0 || body.Length < 32) return null;
        var w = new uint[body.Length / 4];
        Buffer.BlockCopy(body, 0, w, 0, body.Length);
        if (w[0] != 5 || w[1] != 1 || w[3] != 0x44000100 || w[4] != 0 || w[5] != 0xFFFF006F || w[^1] != 0) return null;
        var at = 6;
        var end = w.Length - 1;
        bool Next(out uint value) { value = at < end ? w[at] : 0; return at++ < end; }
        if (!Next(out var layouts) || layouts >> 24 > 8 || (layouts & 0xFFFFFF) > MaxLayouts) return null;
        var result = new Dictionary<uint, Dictionary<uint, uint[]>>();
        for (var i = 0u; i < (layouts & 0xFFFFFF); i++)
        {
            if (!Next(out var key) || !Next(out var windows) || windows >> 24 > 8 || (windows & 0xFFFFFF) > MaxWindows) return null;
            var table = new Dictionary<uint, uint[]>();
            for (var j = 0u; j < (windows & 0xFFFFFF); j++)
            {
                var words = new uint[5];
                if (!Next(out var window)) return null;
                for (var k = 0; k < 5; k++) if (!Next(out words[k])) return null;
                table[window] = words;
            }
            result[key] = table;
        }
        return at == end ? result : null;
    }

    /// <summary>Adds an upload to what is stored: the windows it names are replaced, the others stay (the game uploads in pieces).</summary>
    public static bool Merge(Dictionary<uint, Dictionary<uint, uint[]>> stored, Dictionary<uint, Dictionary<uint, uint[]>> upload)
    {
        var changed = false;
        foreach (var (layout, windows) in upload)
        {
            if (!stored.TryGetValue(layout, out var table)) stored[layout] = table = new();
            if (table.Count + windows.Keys.Count(k => !table.ContainsKey(k)) > MaxWindows) continue;
            foreach (var (window, words) in windows)
                if (!table.TryGetValue(window, out var old) || !old.SequenceEqual(words)) { table[window] = words; changed = true; }
        }
        return changed;
    }

    /// <summary>
    /// The stored layout as the options profile carries it (bit 0x10), in bucket order like the game's own; the Compass
    /// (<see cref="CompassWindow"/>) open or closed as <paramref name="compass"/> says, where it stands as saved.
    /// </summary>
    public static IEnumerable<uint> Words(Dictionary<uint, Dictionary<uint, uint[]>> layout, bool compass = true)
    {
        // MODAC2_DIAG_OPEN_WINDOWS=all (1 December 2026, to see the inventory's figure in the real game: it takes no posted click or key): a diagnostic
        // world returns the five windows of a played character's layout (their places as one player left them) all open at login, a fresh character's too.
        if (Environment.GetEnvironmentVariable("MODAC2_DIAG_OPEN_WINDOWS") is { Length: > 0 })
        {
            layout = layout.ToDictionary(p => p.Key, p => new Dictionary<uint, uint[]>(p.Value));
            if (!layout.ContainsKey(0)) layout[0] = new();
            foreach (var (window, words) in DiagWindows)
                layout[0][window] = layout[0].TryGetValue(window, out var known) ? [.. known[..4], 1u] : [.. words[..4], 1u];
        }
        yield return 0x02000000u | (uint)layout.Count;
        foreach (var (key, windows) in layout.OrderBy(p => p.Key % 47).ThenBy(p => p.Key))
        {
            yield return key;
            yield return 0x02000000u | (uint)windows.Count;
            foreach (var (window, words) in windows.OrderBy(p => p.Key % 47).ThenBy(p => p.Key))
            {
                yield return window;
                for (var k = 0; k < words.Length; k++) yield return window == CompassWindow && k == 4 ? (compass ? 1u : 0u) : words[k];
            }
        }
    }
}
