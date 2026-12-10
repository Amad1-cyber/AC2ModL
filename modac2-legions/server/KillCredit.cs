namespace MODAC2.Server;

/// <summary>
/// Kill credit (0.4.48, the 1.0.00 list's "group tagging, kill credit, experience sharing and loot rights under simultaneous
/// attacks"), Kingsland's rule: the player who did the most damage to a creature in its current life takes the kill. That
/// player gets the experience (shared with their fellowship as before), the gold, the hunt count and the corpse's loot rights.
/// The killing blow alone no longer decides, so one quick hit at the end cannot take another's kill. A top damager who has
/// left the world or is more than <see cref="CreditRange"/> m away is passed over for the next. The record is cleared when
/// the creature dies, respawns or returns home and heals.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>How far from the creature a damager can be and still take the kill.</summary>
    internal const float CreditRange = 120;

    /// <summary>A blow toward the kill's credit, counted in hundredths of its unrounded amount (KingslandScale.Damage).</summary>
    private static void RecordDamage(WorldActor actor, SavedCharacter character, double dealt)
    {
        var hundredths = (uint)Math.Min(uint.MaxValue, Math.Round(Math.Max(0, dealt) * 100));
        if (hundredths == 0) return;
        actor.DamageBy[character.Id] = actor.DamageBy.GetValueOrDefault(character.Id) + hundredths;
    }

    /// <summary>Who takes the kill: the one who did the most damage and is still here, else the killer.</summary>
    private (Connection Client, SavedCharacter Character) KillCredit(WorldActor actor, Connection killer, SavedCharacter killerCharacter)
    {
        foreach (var (id, _) in actor.DamageBy.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key))
        {
            if (id == killerCharacter.Id) break;
            if (_clients.Values.FirstOrDefault(c => c.SceneReady && c.Playing?.Id == id) is { Playing: { } top } topClient &&
                WorldPopulation.Distance(Position(top), actor.At) <= CreditRange)
                return (topClient, top);
        }
        return (killer, killerCharacter);
    }
}
