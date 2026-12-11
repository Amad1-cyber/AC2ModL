// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.UI;

/// <summary>
/// The Beginner's Manual (0.4.75, your "when a player starts his or her character creation, let the player start with a manual, that
/// is opened and all keys are shown in the manual parchment image, a "Beginners manual""): every key the 2002 game gives an action, read
/// from its own key maps (portal.dat 0x1D000000 "gmDefaultMap", 0x1D000001 "DefaultMap", 0x1D000004 the Ctrl map and 0x1D000005 the
/// Shift map; each binding a DirectInput key code). The world gives it to every new character and shows it at the first entry (the
/// Examine panel and the chat), and MOD-AC2S and the Player draw it on a parchment (BeginnersManualForm).
/// </summary>
public static class BeginnersManualText
{
    public const string Title = "Beginner's Manual";
    public const string Subtitle = "Every key of the game, from its own key maps, and how to begin crafting";

    /// <summary>The sections, each a heading and its lines ("keys: what they do").</summary>
    public static readonly (string Heading, (string Keys, string Does)[] Lines)[] Sections =
    [
        ("Moving",
        [
            ("W", "walk forward"),
            ("S or X", "walk back"),
            ("A / D", "turn left / right"),
            ("Z / C", "step aside, left / right"),
            ("Q", "keep running without a key (Q again stops)"),
            ("Space or J", "jump"),
            ("Arrow keys", "walk and turn as well"),
        ]),
        ("Fighting",
        [
            ("` (left of 1)", "take up your weapon and attack what you picked; again to stop"),
            ("Backspace", "pick the nearest foe"),
            ("= / Shift =", "the next foe / the one before"),
            ("K", "the last one that struck you"),
            ("L", "the one you picked last"),
            ("\\", "pick yourself"),
            ("1 to 0", "your shortcut bar: skills and things"),
            ("- / Shift -", "the next shortcut bar / the one before (Ctrl 1 to 0: bar 1 to 10)"),
            ("R", "rise again at your lifestone after a death"),
        ]),
        ("Around you",
        [
            ("F", "use what you picked: talk to people, open chests and corpses, take things"),
            ("] / [", "the next creature / the next player (Ctrl: the nearest, Shift: the one before)"),
            ("O", "the next thing on the ground (Ctrl: the nearest)"),
            ("U", "the next one in your fellowship"),
            ("V", "show everyone's names"),
            ("Mouse", "a click picks, a double-click uses; the wheel zooms"),
            ("Torch", "dungeons are dark: you carry one (@torch gives another); double-click it to put it out"),
        ]),
        ("Windows",
        [
            ("I or F6", "inventory"),
            ("E or F5", "examine what you picked"),
            ("F7 / F8 / F9", "skills / quests / social (fellowship and allegiance)"),
            ("M or F4", "the map"),
            ("F2 / F3", "the radar / the options"),
            ("F11 / F12", "the status bar / the toolbar"),
            ("Numpad /", "hide or show every window"),
            ("Esc", "close a window, or the game's menu"),
            ("Shift Esc", "log out"),
            ("Ctrl P", "a picture of the screen"),
        ]),
        ("Talking",
        [
            ("Enter", "talk to those near you"),
            ("/", "the game's own commands"),
            (";", "your aliases"),
            ("Shift 1 to 4", "chat tabs 1 to 4"),
            ("@help", "Kingsland's own commands, said in the chat"),
        ]),
        // The starter knowledge of the crafts (1 December 2026, your "the GUI must be updated with all crafting starter knowledge"): where the
        // materials come from, how a recipe is made, where to make it, and Arwic's Crafting Hall. Said in the chat, so no keys: the words.
        ("Gathering",
        [
            ("Pickaxe, chisel, mattock", "hold one (any trader sells them) and double-click a mining stone: ore, stone, crystal, rarer finds"),
            ("@chop", "with a hatchet, beside trees: Wood, now and then Elariwood"),
            ("@butcher", "beside a slain beast: Raw Meat; @cook roasts it"),
            ("@materials", "every raw material, its price, and how many you carry"),
        ]),
        ("Crafting",
        [
            ("Starter recipes", "open the Starter tab at any forge, or type @recipes starter to list level-1 gear"),
            ("@recipes WORD", "recipes by name or craft: sword, shield, Copper, Steel, Gold, Toolmaking, Alchemy"),
            ("@recipe ID", "its ingredients, level and your practice (5 makes master it and open the next)"),
            ("@craft ID", "make it, at a forge or beside a vendor; a failure spends half the materials"),
            ("@material NAME COUNT", "buy raw materials at a forge or a vendor"),
            ("Communal Forge", "stands beside every town vendor: half the failures, better makes, a bonus when crafters share it"),
            ("Crafting Hall", "a few steps west of Arwic's heart: every recipe open, every material sold, a forge for each craft, the metal sets of arms and armour"),
            ("@vocations", "your craft levels: Weaponcraft, Armorcraft, Tailoring, Jewelcraft, Alchemy, Toolmaking, Mining, Butchery"),
            ("@extract N / @imbue N", "break a good thing into motes / spend motes at a forge to raise a thing's quality"),
        ]),
        ("Camera (number pad)",
        [
            ("8 / 2", "tilt up / down"),
            ("4 / 6", "swing around left / right"),
            ("5", "behind you again"),
            ("+ / -", "zoom in / out"),
            ("0", "over the shoulder"),
            (". (Del)", "through your own eyes"),
            ("Enter", "the map view"),
            ("7 / 9", "look at the ground / at yourself"),
            ("1 / 3", "swing out left / right"),
            ("Wheel button", "look around with the mouse"),
        ]),
    ];

    /// <summary>The manual as one row a section ("Moving: W walk forward | S or X walk back | ..."): the Examine panel takes at most
    /// 12 rows of up to 480 characters, and wraps each.</summary>
    public static IEnumerable<string> SectionRows()
    {
        // A section too long for one row (Crafting) goes on in the next, "Crafting (more): ...", each row at most RowLength characters.
        foreach (var (heading, lines) in Sections)
        {
            var row = new System.Text.StringBuilder(); var first = true;
            foreach (var part in lines.Select(l => $"{l.Keys} {l.Does}"))
            {
                if (row.Length > 0 && row.Length + part.Length + 3 > RowLength) { yield return row + "."; row.Clear(); first = false; }
                row.Append(row.Length == 0 ? first ? $"{heading}: " : $"{heading} (more): " : " | ").Append(part);
            }
            if (row.Length > 0) yield return row + ".";
        }
    }

    private const int RowLength = 440;

    /// <summary>The manual as rows of text: a heading line, then "keys: what they do" lines.</summary>
    public static IEnumerable<string> Rows()
    {
        foreach (var (heading, lines) in Sections)
        {
            yield return $"-- {heading} --";
            foreach (var (keys, does) in lines) yield return $"{keys}: {does}";
        }
    }
}
