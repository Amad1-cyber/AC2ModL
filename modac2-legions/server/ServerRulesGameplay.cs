// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// The parts of a world's own rules (ServerRules.cs, rules.json) that act inside the game: who may use the test commands, and the
/// level a character starts at. The experience rates, max level, character limit and start gold act where those are given.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>
    /// Whether this player may use the test commands (@xp, @gold, @item, @goto...): on a world started with them on (<c>--dev</c>, or
    /// rules.json's "everyone"), unless the rules keep them for the world's admin accounts ("admins"): then only an admin on a checked
    /// connection (<see cref="MayBeGameMaster"/>: the host's own game, or the bridge after the account's PIN code).
    /// </summary>
    private bool DevFor(Connection client) => _devCommands && (!ServerRules.Current.AdminsOnlyCommands || MayBeGameMaster(client));

    /// <summary>
    /// A character below the world's start level (rules.json) is raised to it as it enters the world: the experience that level asks
    /// for, to spend like any earned experience, with the level's skill credits, health, vigor and attribute points. A start level
    /// raised later lifts the characters below it the same way; nobody is ever lowered.
    /// </summary>
    private void RaiseToStartLevel(SavedCharacter character)
    {
        var start = Math.Min(ServerRules.Current.StartLevel, PlayerProgression.MaximumLevel);
        if (start <= character.Level) return;
        var goal = PlayerProgression.ForNumber(start);
        if (goal.Experience <= character.Experience) return;
        var previous = PlayerProgression.ForNumber(character.Level);
        var given = goal.Experience - character.Experience;
        character.Experience = goal.Experience;
        character.AvailableExperience = checked(character.AvailableExperience + given);
        ApplyLevelGain(null, character, previous, goal);
        Log.Info($"{character.Name} starts at level {goal.Number} (this world's start level): {given:N0} experience to spend.");
    }
}
