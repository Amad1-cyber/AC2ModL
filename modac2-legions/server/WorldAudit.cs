using System.Globalization;
using System.Text;

namespace MODAC2.Server;

/// <summary>
/// The world audit (0.4.50, the 1.0.00 list's "Audit: every town/landmark and dungeon for correct NPCs, terrain height,
/// entrances/exits, missing rooms and misplaced/duplicated objects"): the host command <c>audit</c> writes
/// <c>world-audit-DATE.md</c> beside the saved characters with what the server can check by itself, so the walk through the
/// real game can start from the problems. Per town, the people, vendors, quest givers and creatures within 600 m. Portals
/// with no recovered destination, dungeons with no way in or out, and placements left where no standing surface was found.
/// Pairs of the same object within a metre of each other, and named people placed more than once.
/// </summary>
internal sealed partial class GameServer
{
    private const float AuditTownRadius = 600, AuditTwinMetres = 1;

    private static (uint Entity, uint Identity, uint Cell) TwinKey(WorldActor actor) =>
        (actor.Entity, actor.IsNpc ? WorldPopulation.NpcIdentity(actor) : 0, actor.At.Cell);

    /// <summary>
    /// The same object (one definition) placed twice within a metre in one cell: the later copy is left out. Creatures,
    /// portals, lifestones, traders and quest givers are never touched.
    /// </summary>
    private int RemoveStackedTwins()
    {
        // Without the game folder there is no world to audit (characters only).
        if (_world is null) return 0;
        var removed = 0;
        var candidates = _world.Population.Actors.Values.Where(a => !a.IsCreature && !a.IsPortal && !a.IsLifestone && !a.Temporary &&
            a.StoreOffers.Count == 0 && !_huntGivers.Contains(WorldPopulation.NpcIdentity(a)))
            .GroupBy(TwinKey).ToList();
        foreach (var group in candidates.Where(g => g.Count() > 1))
        {
            var kept = new List<WorldActor>();
            foreach (var actor in group.OrderBy(a => a.Id))
                if (kept.Any(k => WorldPopulation.Distance(k.At, actor.At) <= AuditTwinMetres)) { _world.Population.Remove(actor.Id); removed++; }
                else kept.Add(actor);
        }
        return removed;
    }

    private string WriteWorldAudit()
    {
        var population = _world!.Population;
        var actors = population.Actors.Values.ToList();
        var text = new StringBuilder();
        var stamp = DateTime.Now;
        text.AppendLine($"# Kingsland world audit, {stamp:yyyy-MM-dd HH:mm}").AppendLine();
        text.AppendLine($"{actors.Count(a => a.IsCreature)} creatures, {actors.Count(a => a.IsNpc)} people and objects, {actors.Count(a => a.IsPortal)} portals, " +
                        $"{actors.Count(a => a.IsLifestone)} lifestones. Written by the server's `audit` command; walk the real game from the items below.").AppendLine();

        // Towns: who lives within 600 m.
        text.AppendLine("## Towns").AppendLine();
        text.AppendLine("| Town | People | Vendors | Quest givers | Creatures within 600 m | Lifestones |").AppendLine("| --- | --- | --- | --- | --- | --- |");
        foreach (var town in Events.Towns)
        {
            bool Near(WorldActor a) => OutdoorGrid.IsOutdoor(a.At.Cell) && NpcLifeContent.Apart(a.At.Cell, a.At.X, a.At.Y, town.Cell, town.X, town.Y) <= AuditTownRadius;
            var near = actors.Where(Near).ToList();
            text.AppendLine($"| {town.Name} | {near.Count(a => a.IsNpc && IsPerson(a))} | {near.Count(a => a.StoreOffers.Count > 0)} | " +
                            $"{near.Count(a => _huntGivers.Contains(WorldPopulation.NpcIdentity(a)))} | {near.Count(a => a.IsCreature)} | {near.Count(a => a.IsLifestone)} |");
        }
        text.AppendLine();

        // Portals and dungeons.
        var noDestination = actors.Where(a => a.IsPortal && a.Destination is null && a.HallExits is null).ToList();
        text.AppendLine($"## Portals with no recovered destination ({noDestination.Count})").AppendLine();
        foreach (var portal in noDestination.OrderBy(p => p.At.Cell).Take(60))
            text.AppendLine($"- {portal.Name} 0x{portal.Id:X16} at cell 0x{portal.At.Cell:X8} ({portal.At.X.ToString("0.0", CultureInfo.InvariantCulture)}, {portal.At.Y.ToString("0.0", CultureInfo.InvariantCulture)})");
        if (noDestination.Count > 60) text.AppendLine($"- … and {noDestination.Count - 60} more");
        text.AppendLine();

        var dungeonBlocks = actors.Where(a => OutdoorGrid.IsIndoor(a.At.Cell) && a.IsCreature).Select(a => a.At.Cell >> 16).Distinct().ToList();
        var ways = actors.Where(a => a.IsPortal && a.Destination is { } d && OutdoorGrid.IsIndoor(d.Cell)).Select(a => a.Destination!.Cell >> 16).ToHashSet();
        var exits = actors.Where(a => a.IsPortal && OutdoorGrid.IsIndoor(a.At.Cell)).Select(a => a.At.Cell >> 16).ToHashSet();
        var noWayIn = dungeonBlocks.Where(b => !ways.Contains(b)).ToList();
        var noWayOut = dungeonBlocks.Where(b => !exits.Contains(b)).ToList();
        text.AppendLine($"## Dungeons ({dungeonBlocks.Count} landblocks with creatures underground)").AppendLine();
        text.AppendLine($"- With no portal leading in: {noWayIn.Count}{(noWayIn.Count > 0 ? " (" + string.Join(", ", noWayIn.Take(30).Select(b => $"0x{b:X4}")) + (noWayIn.Count > 30 ? ", …" : "") + ")" : "")}");
        text.AppendLine($"- With no portal leading out: {noWayOut.Count}{(noWayOut.Count > 0 ? " (" + string.Join(", ", noWayOut.Take(30).Select(b => $"0x{b:X4}")) + (noWayOut.Count > 30 ? ", …" : "") + ")" : "")}");
        text.AppendLine();

        // Placements without a verified standing surface, and twins.
        var unresolved = actors.Where(a => population.SurfaceUnresolved.Contains(a.Id)).ToList();
        text.AppendLine($"## Placements left where no standing surface was found ({unresolved.Count})").AppendLine();
        foreach (var a in unresolved.Take(40)) text.AppendLine($"- {a.Name} 0x{a.Id:X16} at cell 0x{a.At.Cell:X8}");
        text.AppendLine();
        var twins = actors.Where(a => !a.Temporary).GroupBy(TwinKey)
            .SelectMany(g => g.SelectMany(a => g.Where(b => b.Id > a.Id && WorldPopulation.Distance(a.At, b.At) <= AuditTwinMetres).Select(b => (a, b)))).ToList();
        text.AppendLine($"## The same object twice within {AuditTwinMetres:0} m ({twins.Count})").AppendLine();
        foreach (var (a, b) in twins.Take(40)) text.AppendLine($"- {a.Name}: 0x{a.Id:X16} and 0x{b.Id:X16} at cell 0x{a.At.Cell:X8}");
        text.AppendLine();
        var repeated = actors.Where(a => a.IsNpc && IsPerson(a) && a.Name.Length > 0 && a.StoreOffers.Count == 0)
            .GroupBy(a => a.Name).Where(g => g.Count() > 1 && !NpcPopulation.ManyOf(g.Key)).OrderByDescending(g => g.Count()).ToList();
        text.AppendLine($"## Named people placed more than once ({repeated.Count})").AppendLine();
        foreach (var g in repeated.Take(40)) text.AppendLine($"- {g.Key} x{g.Count()}");

        var path = Path.Combine(Path.GetDirectoryName(_characters.FilePath)!, $"world-audit-{stamp:yyyyMMdd-HHmm}.md");
        File.WriteAllText(path, text.ToString());
        return $"Host: world audit written to {Path.GetFileName(path)} ({noDestination.Count} portals without a destination, {noWayIn.Count} dungeons without a way in, " +
               $"{noWayOut.Count} without a way out, {unresolved.Count} placements without a surface, {twins.Count} twins, {repeated.Count} repeated names).";
    }
}
