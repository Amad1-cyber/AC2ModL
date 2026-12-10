// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.RegularExpressions;

namespace MODAC2.Server;

/// <summary>
/// A quest's title as the game's Quest window can show it (2 December 2026, your picture of the window: "stroy the Tanglefoot Vermin", and "it's cluttered quest
/// text, solve for all"). The window's list has room for about twelve ems of its bold serif type; a longer title is drawn from its right end and cut at the
/// left, so "Destroy the Tanglefoot Vermin" read "stroy the Tanglefoot Vermin" (measured in the real game: the 27 letters shown are 12.14 ems of Times Bold).
/// <see cref="Display"/> brings every title within <see cref="Budget"/> ems without cutting a word in half: the stand-in note a hunt carries ("(in Kingsland:
/// Banderling Bouncers)") goes, then the small words (the, a, an), then what comes before a colon, and last the words that do not fit are left for three dots.
/// The full title is the first line of the quest's text in the window (<see cref="QuestJournalWire"/>), so nothing is lost.
/// </summary>
internal static class QuestTitles
{
    /// <summary>Ems of the window's title line that may be used (the room measured in the game is 12.1 to 12.5).</summary>
    public const double Budget = 11.9;

    // Times New Roman Bold's advance widths, in thousandths of an em, for the characters of a title.
    private static readonly Dictionary<char, int> Widths = Build();

    private static Dictionary<char, int> Build()
    {
        var w = new Dictionary<char, int>();
        void Set(string chars, int width) { foreach (var c in chars) w[c] = width; }
        Set(" ,.", 250); Set("!:;-()'", 333); Set("\"", 555); Set("/", 278); Set("0123456789", 500); Set("?*#$", 500); Set("&", 833); Set("%", 1000);
        Set("A", 722); Set("B", 667); Set("C", 722); Set("D", 722); Set("E", 667); Set("F", 611); Set("G", 778); Set("H", 778); Set("I", 389); Set("J", 500);
        Set("K", 778); Set("L", 667); Set("M", 944); Set("N", 722); Set("O", 778); Set("P", 611); Set("Q", 778); Set("R", 722); Set("S", 556); Set("T", 667);
        Set("U", 722); Set("V", 722); Set("W", 1000); Set("X", 722); Set("Y", 722); Set("Z", 667);
        Set("a", 500); Set("b", 556); Set("c", 444); Set("d", 556); Set("e", 444); Set("f", 333); Set("g", 500); Set("h", 556); Set("i", 278); Set("j", 333);
        Set("k", 556); Set("l", 278); Set("m", 833); Set("n", 556); Set("o", 500); Set("p", 556); Set("q", 556); Set("r", 444); Set("s", 389); Set("t", 333);
        Set("u", 556); Set("v", 500); Set("w", 722); Set("x", 500); Set("y", 500); Set("z", 444);
        return w;
    }

    /// <summary>The ems a title takes in the Quest window's type (a character the table lacks counts 0.6).</summary>
    public static double Width(string text) => text.Sum(c => Widths.TryGetValue(c, out var w) ? w : 600) / 1000.0;

    /// <summary>The title as the Quest window's list shows it: the same title when it fits, else a shorter one that does.</summary>
    public static string Display(string? title)
    {
        var t = (title ?? "").Trim();
        // The stand-in note ("(in Kingsland: Banderling Bouncers)"): the story has it.
        t = Regex.Replace(t, @"\s*\(in Kingsland:[^)]*\)\s*$", "").Trim();
        if (Width(t) <= Budget) return t;
        // The small words after the first.
        var s = Regex.Replace(t, @"(?<=\S)\s+(?:the|a|an)\s+", " ", RegexOptions.IgnoreCase).Trim();
        if (Width(s) <= Budget) return s;
        // What comes after a colon says the most ("Obelisk Search: the Ruby Obelisk of Arwic": "Ruby Obelisk of Arwic").
        var colon = s.IndexOf(':');
        if (colon > 0 && colon < s.Length - 1)
        {
            var rest = s[(colon + 1)..].Trim();
            if (rest.Length >= 8 && Width(rest) <= Budget) return rest;
        }
        // The words that fit, and three dots.
        var kept = "";
        foreach (var word in s.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = kept.Length == 0 ? word : kept + " " + word;
            if (Width(next + "...") > Budget) break;
            kept = next;
        }
        if (kept.Length == 0) // (a first word wider than the room: its letters that fit)
        {
            var first = s.Split(' ')[0];
            while (first.Length > 1 && Width(first + "...") > Budget) first = first[..^1];
            kept = first;
        }
        return kept + "...";
    }
}
