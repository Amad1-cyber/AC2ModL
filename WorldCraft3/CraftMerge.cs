using System.IO;
using System.Text.Json;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// Send to world (World Craft 1, 0.5.5: your "the update did not reach my server, solve it"): one world's placement edits and species starts put
/// into another world's document. An edit of the same placement replaces the target's; new placements are added; the target's other edits stay.
/// A placement whose template the target world does not have is refused, since the target's server would refuse the whole document.
/// </summary>
internal static class CraftMerge
{
    /// <summary>The source's templates the target's catalog does not have (empty when there is no catalog to check against).</summary>
    public static List<string> MissingTemplates(CraftDocument source, string targetCatalog)
    {
        if (!File.Exists(targetCatalog)) return [];
        using var catalog = JsonDocument.Parse(File.ReadAllText(targetCatalog));
        var ids = catalog.RootElement.EnumerateArray().Select(a => a.GetProperty("Id").GetString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var placed = source.Actors.Where(a => a.Enabled).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return source.Actors.Where(a => a.Role != CraftPlacementRole.GroundItem && !ids.Contains(a.TemplateId)).Select(a => $"{a.Name} ({a.TemplateId})")
            .Concat((source.Quests ?? []).Where(q => !ids.Contains(q.Target) || (!ids.Contains(q.Giver) && !placed.Contains(q.Giver)))
                .Select(q => $"{q.Title}'s giver or creature")).ToList();
    }

    public static (int Added, int Replaced, int Starts, int Regions) Into(CraftDocument source, CraftDocument target)
    {
        int added = 0, replaced = 0;
        foreach (var actor in source.Actors)
        {
            var at = target.Actors.FindIndex(a => a.Id.Equals(actor.Id, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) { target.Actors[at] = CraftDocument.Clone(actor); replaced++; }
            else { target.Actors.Add(CraftDocument.Clone(actor)); added++; }
        }
        foreach (var start in source.PlayerStarts) target.PlayerStarts[start.Key] = CraftDocument.Clone(start.Value);
        foreach (var region in source.Regions)
        {
            var at = target.Regions.FindIndex(r => r.Id == region.Id);
            if (at >= 0) target.Regions[at] = CraftDocument.Clone(region);
            else target.Regions.Add(CraftDocument.Clone(region));
        }
        if (source.Quests is { Count: > 0 } quests)
        {
            target.Quests ??= new();
            foreach (var quest in quests)
            {
                var at = target.Quests.FindIndex(q => q.Id == quest.Id);
                if (at < 0) target.Quests.Add(quest);
                else if (target.Quests[at] == quest || target.Quests[at].Giver.Equals(quest.Giver, StringComparison.OrdinalIgnoreCase)) target.Quests[at] = quest;
                else throw new InvalidDataException($"{quest.Title} has a conflicting quest ID in the target world.");
            }
        }
        return (added, replaced, source.PlayerStarts.Count, source.Regions.Count);
    }
}
