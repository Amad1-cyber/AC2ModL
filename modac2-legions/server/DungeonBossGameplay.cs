namespace MODAC2.Server;

/// <summary>
/// Dungeon bosses, Kingsland's own (the 2002 data marks no boss): each dungeon's strongest creature (highest level, then most
/// health), or the kind its content update names (<c>"warden"</c>), is its warden, an "Elder" one: <see cref="WardenLevels"/> more levels, <see cref="WardenHealth"/> times the health,
/// <see cref="WardenExperience"/> times the experience, <see cref="WardenDamage"/> times the damage, a little larger. Everyone in the world hears when one is defeated, and it
/// returns after <see cref="WardenRespawnSeconds"/> instead of the usual 30. <c>@dungeons</c> names each dungeon's warden.
/// </summary>
internal sealed partial class GameServer
{
    private const uint WardenLevels = 3;
    // Health: the creature's own since 1.0.2 (your "reduce the wardens health by 3/4th of subtraction", 4 December 2026: 4x less three
    // quarters); it was 4x. The experience stays 4x.
    private const float WardenHealth = 1, WardenExperience = 4, WardenDamage = 1.5f, WardenScale = 1.3f;
    private const float WardenRespawnSeconds = 600;

    /// <summary>The warden of each dungeon, by its landblock.</summary>
    private readonly Dictionary<uint, WorldActor> _wardens = new();

    private void CrownDungeonBosses()
    {
        if (_world is null) return;
        foreach (var dungeon in _world.Population.DungeonList)
        {
            // A content update may name the dungeon's warden (the Hovel's Dank Vermin Filth King); else its strongest creature.
            var named = Live.WardenKind(dungeon.Landblock, LiveWorld.Today);
            var strongest = _world.Population.Actors.Values
                // Not another dungeon's warden standing here (a sealed dungeon's, 1.0.1): crowned twice it was an "Elder Elder" of this one.
                .Where(a => a.IsCreature && !a.Temporary && a.WardenOf is null && a.At.Cell >> 16 == dungeon.Landblock && DungeonCells.IsIndoor(a.At.Cell))
                .OrderByDescending(a => named is not null && a.Name.Equals(named, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(a => a.Level).ThenByDescending(a => a.Maximum).FirstOrDefault();
            if (strongest is null) continue;
            strongest.Name = "Elder " + strongest.Name;
            strongest.NativeName = null;
            strongest.Level += WardenLevels;
            strongest.Maximum = (uint)Math.Round(strongest.Maximum * WardenHealth);
            strongest.Health = strongest.Maximum;
            strongest.Damage = (uint)Math.Max(1, Math.Round(strongest.Damage * WardenDamage));
            strongest.Xp = (uint)Math.Round(strongest.Xp * WardenExperience);
            strongest.Scale *= WardenScale;
            strongest.WardenOf = dungeon.Name;
            // A dungeon the 2002 game cannot draw (content/dungeons.json "sealed"): its warden stands where the game draws it instead (1.0.1, your
            // "at the Arwic Mines, there is no Warden inside, create a spawn of the Warden": the New Arwic Mines' warden in the Arwic Mines).
            if (dungeon.WardenAt is { } elsewhere)
            {
                var at = _world.Population.Surfaces.NearestGround(elsewhere) ?? elsewhere;
                // Reinsert the actor so scene discovery also finds it in the destination landblock.
                _world.Population.Remove(strongest.Id);
                strongest.At = strongest.SpawnAt = at with { Heading = strongest.At.Heading };
                _world.Population.Add(strongest);
                Log.Info($"Dungeon bosses: {strongest.Name}, the warden of {dungeon.Name}, stands at cell 0x{at.Cell:X8} ({at.X:0.0}, {at.Y:0.0}, {at.Z:0.0}): {dungeon.Name} are sealed.");
            }
            _wardens[dungeon.Landblock] = strongest;
        }
        Log.Info($"Dungeon bosses: {_wardens.Count} dungeons have a warden (each one's strongest creature as an Elder one: " +
                 $"+{WardenLevels} levels, {WardenHealth}x health, {WardenExperience}x experience, {WardenDamage}x damage; back after {WardenRespawnSeconds / 60:0} minutes).");
    }

    /// <summary>The warden a dungeon has, for @dungeons.</summary>
    private string WardenLine(uint landblock) =>
        _wardens.TryGetValue(landblock, out var warden) ? $" Its warden: {warden.Name}, level {warden.Level}{(warden.Health == 0 ? " (defeated; back soon)" : "")}." : "";

    /// <summary>A warden's defeat, told to everyone in the world.</summary>
    private void AnnounceWardenDefeat(SavedCharacter character, WorldActor actor)
    {
        if (actor.WardenOf is not { } dungeon) return;
        var text = $"{character.Name} has defeated {actor.Name}, the warden of {dungeon}!";
        foreach (var listener in _clients.Values.Where(c => c.SceneReady && c.Playing is not null)) listener.Send(Script2002.Chat(text, 8));
        Log.Info(text);
    }
}
