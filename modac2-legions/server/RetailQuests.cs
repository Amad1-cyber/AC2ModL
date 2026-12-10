// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.RegularExpressions;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>What a retail quest asks, read from its journal text.</summary>
internal enum RetailQuestKind { Unknown, Hunt, Boss, Shard }

/// <summary>
/// One of Asheron's Call 2's own quests as the installed 2002 data holds it (your "add all Asheron's Call 2's Fallen Kings
/// quests"): its quest id (the QuestId enum, e.g. 0x4000000B QuestArmoredilloHunt), its name and description, and the journal
/// line of each phase, as StringInfos the game itself shows. The rules that ran them lived on Turbine's servers; what each
/// asks is read from its journal ("Kill 10 Sandy Armoredilloes.", "Slay the Sclavus Chosen in the Ariaki Vault.", "Use the
/// Ariaki Shard.").
/// </summary>
internal sealed record RetailQuest(uint Id, string Class, string Name, StringInfo? NameInfo, string Description,
    StringInfo[] JournalInfos, string[] Journal, RetailQuestKind Kind, string Target, uint Goal, string Place)
{
    public int Phases => Journal.Length;
}

internal static class RetailQuests
{
    /// <summary>
    /// Every quest class of the installed script library ("Quest…") whose data record reads: root words [quest id][name][…]
    /// [category][phase table][description]…, the phase table a hash of phase number to a PhaseInfo whose last word names the
    /// phase's journal text.
    /// </summary>
    public static List<RetailQuest> Load(DatReader portal, Func<StringInfo?, string> resolve)
    {
        var quests = new List<RetailQuest>();
        using var library = portal.getFileReader(new DataId(0x56000005));
        var classes = new WLib(library, SectionType.VTable).byteStream.vTable.packageNameToType;
        foreach (var (name, type) in classes.Where(p => p.Key.StartsWith("Quest", StringComparison.Ordinal) && p.Key.Length > 5).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var did = new DataId(0x70000000u | (uint)type);
            if (!portal.contains(did) || WState.Read(portal.readFileBytes(did)) is not { Count: > 0 } members) continue;
            var root = members[0].Fields;
            if (root.Length < 6 || root[0] >> 28 != 4) continue;
            var nodes = members.ToDictionary(m => m.Id);
            StringInfo? Text(uint id) => nodes.GetValueOrDefault(id)?.Text;
            string Read(uint id) => Clean(resolve(Text(id)));
            var phases = nodes.GetValueOrDefault(root[4])?.Hash ?? new Dictionary<uint, uint>();
            var journalInfos = new List<StringInfo>(); var journal = new List<string>();
            foreach (var (_, phase) in phases.OrderBy(p => p.Key))
            {
                if (nodes.GetValueOrDefault(phase) is not { Fields.Length: >= 4 } info || Text(info.Fields[^1]) is not { } line) continue;
                journalInfos.Add(line); journal.Add(Clean(resolve(line)));
            }
            var title = Read(root[1]);
            if (title.Length == 0 || title.StartsWith('<')) title = Readable(name);
            var description = Read(root[5]);
            var (kind, target, goal, place) = Objective(journal.FirstOrDefault(j => j.Length > 0) ?? "", title);
            quests.Add(new RetailQuest(root[0], name, title, Text(root[1]), description.StartsWith("Description for") ? "" : description,
                journalInfos.ToArray(), journal.ToArray(), kind, target, goal, place));
        }
        return quests;
    }

    /// <summary>A quest's text without the game's grammar tags ("[E]", "[v]") and spare spaces.</summary>
    private static string Clean(string text) => Regex.Replace(Regex.Replace(text, @"\[[A-Za-z]{1,4}\]", ""), @"[ \t]+", " ").Trim();

    /// <summary>A class name as words: "QuestAncientPeriaptTopaz" reads "Ancient Periapt Topaz".</summary>
    internal static string Readable(string className) =>
        Regex.Replace(className.StartsWith("Quest", StringComparison.Ordinal) ? className[5..] : className, "(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ").Trim();

    /// <summary>What the first phase's journal asks: kill N of a kind, slay a boss (in a vault), or use a shard.</summary>
    internal static (RetailQuestKind Kind, string Target, uint Goal, string Place) Objective(string journal, string title)
    {
        if (Regex.Match(journal, @"Kill (?<n>\d+) (?<who>[^.\n]+?)\.") is { Success: true } kill)
            return (RetailQuestKind.Hunt, Singular(kill.Groups["who"].Value.Trim()), uint.Parse(kill.Groups["n"].Value), "");
        if (Regex.Match(journal, @"Slay the (?<who>[^.\n]+?)(?: in the (?<where>[^.\n]+?))?\.") is { Success: true } slay)
            return (RetailQuestKind.Boss, slay.Groups["who"].Value.Trim(), 1, slay.Groups["where"].Value.Trim());
        // The Legions data's single kills, each one creature by name: "Descend into the depths of the New Arwic Mines and kill the
        // Drudge Taskmaster.", "Kill the Alpha Lasher.", "Find and slay a maturing Olthoi Drone.", "Kill a Sanguine Bloodstone and
        // get a Bloodstone Fragment from it." They are hunts of one, offered where the world places the creature.
        if (Regex.Match(journal, @"Descend (?:in)?to the depths of (?:the )?(?<where>[^.\n]+?) and (?:kill|slay) (?:the |an? )?(?<who>[^.\n]+?)\.") is { Success: true } descend)
            return (RetailQuestKind.Hunt, descend.Groups["who"].Value.Trim(), 1, descend.Groups["where"].Value.Trim());
        if (Regex.Match(journal, @"^\s*(?:Kill|Find and slay|Slay) (?:the |an? )(?:maturing )?(?<who>[A-Z][^.,\n]+?)(?: and [a-z][^.\n]*)?\.") is { Success: true } one)
            return (RetailQuestKind.Hunt, one.Groups["who"].Value.Trim(), 1, "");
        if (Regex.Match(journal + " " + title, @"(?:Use the )?(?<what>[A-Z][\w' ]+? Shard)") is { Success: true } shard)
            return (RetailQuestKind.Shard, shard.Groups["what"].Value.Trim(), 1, "");
        return (RetailQuestKind.Unknown, "", 0, "");
    }

    /// <summary>One of a kind, as the world names its creatures: "Sandy Armoredilloes" → "Sandy Armoredillo".</summary>
    internal static string Singular(string plural)
    {
        if (plural.EndsWith("oes", StringComparison.Ordinal)) return plural[..^2];
        if (plural.EndsWith("ies", StringComparison.Ordinal)) return plural[..^3] + "y";
        if (plural.EndsWith("ves", StringComparison.Ordinal)) return plural[..^3] + "f";
        if (plural.EndsWith("ches", StringComparison.Ordinal) || plural.EndsWith("shes", StringComparison.Ordinal)) return plural[..^2];
        if (plural.EndsWith('s') && !plural.EndsWith("ss", StringComparison.Ordinal)) return plural[..^1];
        return plural;
    }
}
