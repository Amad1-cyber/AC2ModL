// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Standing torches in the dungeons (2 December 2026, your "update/restore/refresh ... props ... for the worlds places" and "the hovel is very
/// dark, it must be lit enough to see"). The 2002 data holds the dungeons' rooms but no lamps, and the captures never saw the restored
/// dungeons' furniture, so the one prop every dungeon gets is light: two Standing Torches where one arrives (beside the exit portal) and two
/// beside its warden's chest. Each is drawn with the Torch's own look (its flame and the light that goes with it, 0x1F000409) as the Torch a character drops on the ground is drawn (its own item
/// class, 0x47001274), not picked up; a double-click only says what it is. Taking the Torch from the arrival is for the Torch each character carries (TorchGameplay.cs).
/// </summary>
internal sealed partial class GameServer
{
    private const ulong FirstProp = 0x8140FB0000000000UL;
    /// <summary>The Torch's look: its flame, with the light the game draws from it.</summary>
    private const uint TorchLook = 0x1F000409;
    private readonly HashSet<ulong> _props = new();

    /// <summary>Scale of a Standing Torch against the one carried in a hand (MODAC2_PROP_SCALE for the real-game check of how big it should be).</summary>
    private static float TorchScale => float.TryParse(Environment.GetEnvironmentVariable("MODAC2_PROP_SCALE"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var s) && s is > 0.2f and < 10 ? s : 2.5f;

    /// <summary>How a Standing Torch is turned (w, x, y, z): the Torch's model is drawn for a hand, so it is turned to stand (MODAC2_PROP_ORIENT for the real-game check of which turn that is).</summary>
    private static float[] TorchOrientation
    {
        get
        {
            var parts = (Environment.GetEnvironmentVariable("MODAC2_PROP_ORIENT") ?? "").Split(',');
            return parts.Length == 4 && parts.All(p => float.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                ? parts.Select(p => float.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : [0.70710678f, 0.70710678f, 0, 0]; // a quarter turn about the east axis: the model's length (drawn lying for a hand) stands up
        }
    }

    private int PlaceDungeonTorches()
    {
        if (_world is null) return 0;
        var population = _world.Population;
        var placed = 0u;
        foreach (var dungeon in population.DungeonList.OrderBy(d => d.Landblock))
        {
            var anchors = new List<(Placement At, string Where)> { (dungeon.Exit.At, "the way in") };
            if (_wardens.TryGetValue(dungeon.Landblock, out var warden)) anchors.Add((warden.SpawnAt, "the warden's chest"));
            foreach (var (anchor, where) in anchors)
                foreach (var (dx, dy) in new[] { (-2.2f, 1.6f), (2.2f, -1.6f) })
                {
                    // On the floor of the room the anchor stands in, a couple of metres to each side of it (the chest stands 2 m to the east of its warden).
                    var wanted = anchor with { X = anchor.X + dx, Y = anchor.Y + dy, Heading = 0 };
                    if (population.Surfaces.NearestGround(wanted) is not { } ground || ground.Cell != anchor.Cell || MathF.Abs(ground.Z - anchor.Z) > 0.6f) continue;
                    if (population.Actors.Values.Any(a => !a.IsCreature && a.At.Cell == ground.Cell && WorldPopulation.Distance(a.At, ground) < 1.2f)) continue;
                    var id = FirstProp | placed++;
                    population.Add(new WorldActor
                    {
                        Id = id, Entity = TorchEntity, Visual = TorchLook, Type = 0, Name = "Standing Torch",
                        At = ground, SpawnAt = ground, Scale = TorchScale, Orientation = TorchOrientation,
                        Description = $"A torch burning in an iron stand beside {where} of {dungeon.Name}.",
                    });
                    _props.Add(id);
                }
        }
        Log.Info($"Dungeon props: {_props.Count} Standing Torches beside the way in and the warden's chest of {population.DungeonList.Count} dungeons.");
        return _props.Count;
    }

    /// <summary>A double-click on a Standing Torch: what it is. False when the object is not one.</summary>
    private bool UseProp(Connection client, WorldActor actor)
    {
        if (!_props.Contains(actor.Id)) return false;
        client.Send(Script2002.Chat($"{actor.Name}: it burns for whoever comes down here. (Your own Torch, double-clicked, lights your way as you go: @torch gives one.)", 8));
        return true;
    }
}
