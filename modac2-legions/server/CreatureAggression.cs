namespace MODAC2.Server;

/// <summary>
/// When a creature starts a fight by itself, how it hunts a player down, when it flees, and when a fight is called off.
/// The noticing distance is the creature's own (its recovered profile's perception). The rest is Kingsland's (0.4.53, your
/// "enemies must be when struck to then approach the player and get angry and fight, if low on health they must run away
/// and retreat ... if they sight the player they must go hostile and stalk the player to death"):
/// <list type="bullet">
/// <item>A creature turns hostile on sight: it notices any player within its perception whom it can see and reach, whatever
/// their levels (until 0.4.52 only players at most two levels below it). It looks for a fight only while it is at home, so one
/// that has just given up walks home first.</item>
/// <item>Struck, or on noticing someone, it turns on them: it takes its fighting stance and taunts where its model can.</item>
/// <item>It stalks its prey: it follows while it can see them (within <see cref="StalkSight"/>), then goes where it last saw
/// them, and gives up only once it has lost them for <see cref="LoseTrackSeconds"/>, when they go where it cannot follow, or
/// when it is led <see cref="StalkLeash"/> from home.</item>
/// <item>At <see cref="FleeHealthPercent"/>% of its health, or on its last point (health is in whole points since 0.4.60: a
/// creature of 5 health is never at 15%), it turns and flees for <see cref="FleeSeconds"/> s, once a life
/// (outdoors; not a dungeon's warden or a world event's creature). Its attacker then decides: one who kept after it (within
/// <see cref="FleeFollow"/> m) it fights to the death; from one who let it go it retreats home. There it recovers its health
/// once it has been left alone for <see cref="RecoverSeconds"/> s; until then, found again, it fights to the death.</item>
/// </list>
/// </summary>
internal static class CreatureAggression
{
    /// <summary>Native perception still applies, with a wider upper bound for alert creatures.</summary>
    public const float NoticeCap = 48f;
    /// <summary>The gap within which a hostile creature keeps its prey in sight (0.4.52 and before: the end of every chase, 60 m).</summary>
    public const float StalkSight = 80f;
    /// <summary>How long a creature that has lost sight of its prey keeps looking for it before it gives up.</summary>
    public const float LoseTrackSeconds = 10f;
    /// <summary>How far from its spawn point a creature hunts a player at most (its native leash, if longer).</summary>
    public const float StalkLeash = 160f;
    /// <summary>A hostile creature's stride every half second: 4 m/s, slower than a running player, so running away works.</summary>
    public const float ChaseStep = 2f;
    /// <summary>The walk home after a fight, every half second (3 m/s).</summary>
    public const float HomeStep = 1.5f;

    /// <summary>A player's body on the ground (the game's character models are about this wide).</summary>
    public const float PlayerRadius = 0.5f;
    /// <summary>The space a melee creature leaves between its body and its prey's.</summary>
    public const float StandOffGap = 0.4f;
    /// <summary>The nearest and farthest a melee creature stands from its prey, centre to centre.</summary>
    public const float StandOffMin = 1.2f, StandOffMax = CreatureRoles.MeleeReach - 0.5f;

    /// <summary>
    /// Where a melee creature stands to fight, centre to centre: its body's edge just short of its prey's, by its own size
    /// (<paramref name="bodyRadius"/>, from its model; 0 when unknown). Until build 236 every melee creature stopped 3.5 m away,
    /// which with the game's camera put a small one such as a Cutter Beetle right behind the player's own body: it vanished
    /// while the player faced it and blinked back as either moved (your report "enemies don't appear whole", 10 December).
    /// </summary>
    public static float StandOff(float bodyRadius) =>
        Math.Clamp(PlayerRadius + (bodyRadius > 0 ? bodyRadius : DefaultBodyRadius) + StandOffGap, StandOffMin, StandOffMax);

    /// <summary>Within this many degrees of straight ahead of a player, the game's camera (behind the player) shows the player's
    /// own body in front of a creature fighting there: a small one such as a Cutter Beetle is hidden by it, whatever its distance.</summary>
    public const float HiddenCone = 25f;
    /// <summary>How far to one side of the way its prey faces a melee creature that stood in <see cref="HiddenCone"/> moves to fight.</summary>
    public const float FlankAngle = 40f;

    /// <summary>
    /// Where a melee creature should stand to fight its prey: <paramref name="standOff"/> metres from it, and not straight ahead of
    /// the way it faces (its <see cref="Placement.Heading"/>, as its game reports it) but <see cref="FlankAngle"/> to the side the
    /// creature is on, where the camera behind the player shows it (build 236, your report that enemies did not appear whole when
    /// you fought them: they stood right behind your character's body from the camera). Null when it already stands well: out of
    /// <see cref="HiddenCone"/> and within half a metre of its distance. Outdoors, or in one room or dungeon (its own frame).
    /// </summary>
    public static Placement? FightingSpot(Placement prey, Placement creature, float standOff)
    {
        var outdoors = OutdoorGrid.IsOutdoor(prey.Cell) && OutdoorGrid.IsOutdoor(creature.Cell);
        if (!outdoors && prey.Cell >> 16 != creature.Cell >> 16) return null;
        var dx = creature.X - prey.X; var dy = creature.Y - prey.Y;
        if (outdoors)
        {
            dx += ((int)(creature.Cell >> 24) - (int)(prey.Cell >> 24)) * OutdoorGrid.Block;
            dy += ((int)((creature.Cell >> 16) & 255) - (int)((prey.Cell >> 16) & 255)) * OutdoorGrid.Block;
        }
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        // Headings run clockwise from north (+y), a turn in 255 steps (CreaturePath.HeadingOf).
        var facing = prey.Heading * 2 * MathF.PI / 255;
        var relative = distance > 0.05f ? MathF.Atan2(dx, dy) - facing : 0;
        while (relative > MathF.PI) relative -= 2 * MathF.PI;
        while (relative <= -MathF.PI) relative += 2 * MathF.PI;
        var hidden = MathF.Abs(relative) < HiddenCone * MathF.PI / 180;
        if (!hidden && MathF.Abs(distance - standOff) <= 0.5f) return null;
        var side = hidden ? (relative >= 0 ? 1 : -1) * FlankAngle * MathF.PI / 180 : relative;
        var (cell, x, y) = OutdoorGrid.Offset(prey.Cell, prey.X, prey.Y, MathF.Sin(facing + side) * standOff, MathF.Cos(facing + side) * standOff);
        return creature with { Cell = cell, X = x, Y = y, Z = prey.Z };
    }

    /// <summary>The body radius taken for a creature whose model does not say (it stands 1.5 m away).</summary>
    public const float DefaultBodyRadius = 0.6f;
    /// <summary>Health at which a creature flees, as a percentage of its maximum.</summary>
    public const uint FleeHealthPercent = 15;
    public const float FleeSeconds = 6f;
    /// <summary>A fleeing creature's stride every half second (4.5 m/s).</summary>
    public const float FleeStep = 2.25f;
    /// <summary>An attacker within this distance when the flight ends has kept after it: it fights on.</summary>
    public const float FleeFollow = 20f;
    /// <summary>How long a creature that retreated must be left alone at home before it recovers its health.</summary>
    public const float RecoverSeconds = 30f;
    /// <summary>The 2002 data's taunt (Melee_Taunt1), played by a creature that turns hostile where its model has it.</summary>
    public const uint TauntBehavior = 0x41000102;

    /// <summary>"Home" means this close to the spawn point.</summary>
    public const float HomeRadius = 2f;

    /// <summary>
    /// Seconds after the game finishes drawing the scene (a login, a resurrection, a recall, a portal trip) during which no
    /// creature starts a fight with the player. Without it a character that logged out mid-fight could be killed before
    /// the game had even shown it the world (seen in the real game, 2026-11-27). The server's own rule.
    /// </summary>
    public const float ArrivalGrace = 10f;

    /// <summary>How often an idle creature looks around, in seconds.</summary>
    public const float LookEvery = 1f;

    public static float NoticeRadius(WorldActor creature) => Math.Min(creature.Perception, NoticeCap);

    /// <summary>Whether this creature, standing where it is, would start a fight with this player (at any level since 0.4.53).</summary>
    public static bool WouldAttack(WorldActor creature, SavedCharacter player, float distance) =>
        creature.IsCreature && creature.Health > 0 && player.Health > 0 &&
        creature.Perception > 0 && distance <= NoticeRadius(creature) &&
        WorldPopulation.Distance(creature.At, creature.SpawnAt) <= HomeRadius;

    /// <summary>Whether the creature has been drawn further from its spawn point than its profile's own leash.</summary>
    public static bool BeyondLeash(WorldActor creature) =>
        creature.Homesick > 0 && WorldPopulation.Distance(creature.At, creature.SpawnAt) > creature.Homesick;

    /// <summary>Whether the creature has been led further from home than it hunts anyone (<see cref="StalkLeash"/>).</summary>
    public static bool BeyondStalk(WorldActor creature) =>
        WorldPopulation.Distance(creature.At, creature.SpawnAt) > Math.Max(StalkLeash, creature.Homesick);

    /// <summary>
    /// Whether this creature flees now: low on health, not yet fled this life, outdoors (the server knows no walls indoors, so
    /// a creature in a dungeon turns at bay), and not a warden or a world event's creature.
    /// </summary>
    public static bool ShouldFlee(WorldActor creature) =>
        !creature.Fled && creature.FleeUntil == 0 && creature.Health > 0 && creature.WardenOf is null && !creature.Temporary &&
        OutdoorGrid.IsOutdoor(creature.At.Cell) &&
        (HealthLeft(creature) * 100 <= creature.Maximum * (double)FleeHealthPercent || creature.Health == 1 && creature.Maximum > 1);

    /// <summary>What is left of a creature's health, in whole points (0.4.60: blows take whole points).</summary>
    public static double HealthLeft(WorldActor creature) => creature.Health;

    /// <summary>A place <paramref name="metres"/> from <paramref name="place"/>, straight away from <paramref name="threat"/> (outdoors).</summary>
    public static Placement AwayFrom(Placement place, Placement threat, float metres)
    {
        var dx = place.X - threat.X + ((int)(place.Cell >> 24) - (int)(threat.Cell >> 24)) * OutdoorGrid.Block;
        var dy = place.Y - threat.Y + ((int)((place.Cell >> 16) & 255) - (int)((threat.Cell >> 16) & 255)) * OutdoorGrid.Block;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        if (!(length >= 0.01f)) { dx = 1; dy = 0; length = 1; }
        var (cell, x, y) = OutdoorGrid.Offset(place.Cell, place.X, place.Y, dx / length * metres, dy / length * metres);
        return place with { Cell = cell, X = x, Y = y };
    }

    public static bool AtHome(WorldActor creature) => WorldPopulation.Distance(creature.At, creature.SpawnAt) <= 0.5f;

    /// <summary>
    /// Whether a creature in one cell can reach a player in another at all: both outdoors, the same room, or rooms of one
    /// dungeon or building that see each other (<paramref name="sees"/>). The 2002 data has no passage between the landscape and
    /// its rooms, so a creature outside never notices or strikes a player inside, or the other way round, through a wall (0.4.44,
    /// the 1.0.00 list's "prevent attacks through inaccessible walls"). Outdoors, walls and rocks are judged by
    /// <see cref="SurfacePlacement.OutdoorSight"/>.
    /// </summary>
    public static bool Reachable(uint creatureCell, uint playerCell, Func<uint, uint, bool> sees) =>
        OutdoorGrid.IsOutdoor(creatureCell)
            ? OutdoorGrid.IsOutdoor(playerCell)
            : creatureCell == playerCell || OutdoorGrid.SameDungeon(creatureCell, playerCell) && sees(creatureCell, playerCell);
}
