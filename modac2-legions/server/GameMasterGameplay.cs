// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// GM mode (0.4.59, your "add to the Admin characters made, a "GM" mode, high hp/defense/gold"): every character of an admin
/// account (<c>admins.json</c>) is a Game Master while it plays through a checked connection, the same rule as the host's commands
/// in chat (<see cref="AdminRule"/>: the host's own game, or the online world's bridge after the account's password). A player on
/// the LAN who connects directly could name any account, so such a connection never has it. A Game Master has
/// <see cref="HealthFactor"/> times the level's health (and regains it that much faster), <see cref="ArmourBonus"/> more armour
/// (creatures' blows do a tenth of their damage or less), <see cref="DefenceFactor"/> times the defence rating (blows land far
/// less often), and a purse filled to <see cref="Gold"/> each time it enters the world. On by default; <c>@gm off</c> plays the
/// character like anyone else's and is saved with it, <c>@gm on</c> brings GM mode back, <c>@gm</c> tells which is in force.
/// </summary>
internal static class GameMasterRules
{
    public const uint HealthFactor = 10;
    public const int ArmourBonus = 900;
    public const double DefenceFactor = 4;
    public const uint Gold = 1_000_000;
    /// <summary>Every attack of a Game Master's does this much (0.4.60, your "GM should do 500 damage each attack").</summary>
    public const uint Blow = 500;

    public static string Summary =>
        $"{HealthFactor} times your health, {ArmourBonus} more armour (blows do {ArmourRule.Percent(ArmourBonus)}% of their damage or less), " +
        $"{DefenceFactor:0} times your defence, {Blow} damage with every attack, and your purse filled to {Gold:N0} gold each time you enter the world";
}

internal sealed partial class GameServer
{
    /// <summary>Whether this connection's character may be a Game Master: an admin account on a checked connection.</summary>
    private bool MayBeGameMaster(Connection client) => AdminRule.MayActAsHost(Admins.Contains(client.Account), client.Endpoint.Address);

    /// <summary>
    /// GM mode on or off, decided afresh at each world entry (before the character's data goes out) and again by <c>@gm</c>.
    /// Coming on fills the purse and, unless the character is dead, its health to the raised maximum; going off brings health
    /// back within the level's maximum.
    /// </summary>
    private void ApplyGameMaster(Connection client, SavedCharacter character, bool entering)
    {
        var was = character.GameMaster && !entering;
        character.GameMaster = !character.GameMasterOff && MayBeGameMaster(client);
        if (character.GameMaster && !was)
        {
            if (character.Gold < GameMasterRules.Gold) character.Gold = GameMasterRules.Gold;
            if (character.Health > 0) character.Health = character.HealthCap;
        }
        character.Health = Math.Min(character.Health, character.HealthCap);
    }

    /// <summary>
    /// <c>@gm</c> (which is in force, after checking the account again), <c>@gm on</c>, <c>@gm off</c>: GM mode for the
    /// characters of an admin account. An account made an admin while playing becomes a Game Master at its first <c>@gm</c>; one
    /// taken out of admins.json loses it there (and at its next entry either way).
    /// </summary>
    private bool HandleGameMasterCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (command.Equals("@maxlevel", StringComparison.OrdinalIgnoreCase)) return HandleMaxLevelCommand(client);
        if (!command.Equals("@gm", StringComparison.OrdinalIgnoreCase) && !command.StartsWith("@gm ", StringComparison.OrdinalIgnoreCase)) return false;
        if (client.Playing is not { } character) return false;
        var word = command[3..].Trim().ToLowerInvariant();
        if (word is not ("" or "on" or "off"))
        {
            client.Send(Script2002.Chat("Use @gm (whether GM mode is on), @gm on or @gm off.", 8));
            return true;
        }
        var was = character.GameMaster;
        var allowed = MayBeGameMaster(client);
        if (allowed && word.Length > 0) character.GameMasterOff = word == "off";
        ApplyGameMaster(client, character, entering: false);
        if (character.GameMaster != was)
        {
            GameMasterChanged(client, character);
            Log.Info($"{character.Name} (account {client.Account}): GM mode {(character.GameMaster ? "on" : "off")}.");
        }
        _characters.Save();
        client.Send(Script2002.Chat(!allowed
            ? Admins.Contains(client.Account)
                ? "GM mode works only through the online world (where your password is checked) or on the host's PC."
                : "Only the characters of an admin account have GM mode."
            : character.GameMaster
                ? $"GM mode is on: {GameMasterRules.Summary}. @gm off plays this character like anyone else's."
                : "GM mode is off: this character plays like anyone else's. @gm on brings it back.", 8));
        return true;
    }

    /// <summary>
    /// <c>@maxlevel</c> (2 December 2026, your "add to GM mode, @maxlevel to change to the maximum level with that command" and "max level is only for the GM"):
    /// a Game Master character in GM mode (an admin account's, <c>@gm on</c>) is brought to the level table's last level at once, with the experience, skill
    /// credits and maximums of every level on the way; anyone else is told it is the Game Masters' command and nothing changes.
    /// </summary>
    private bool HandleMaxLevelCommand(Connection client)
    {
        if (client.Playing is not { } character) return false;
        if (!character.GameMaster)
        {
            client.Send(Script2002.Chat("@maxlevel is only for a Game Master: a character of an admin account in GM mode (@gm on).", 8));
            return true;
        }
        var last = PlayerProgression.Last;
        if (character.Level >= last.Number)
        {
            client.Send(Script2002.Chat($"You are at the maximum level, {last.Number}, already.", 8));
            return true;
        }
        var previous = PlayerProgression.ForNumber(character.Level);
        character.AvailableExperience = checked(character.AvailableExperience + (last.Experience - Math.Min(character.Experience, last.Experience)));
        character.Experience = Math.Max(character.Experience, last.Experience);
        ApplyLevelGain(client, character, previous, PlayerProgression.ForExperience(character.Experience));
        Script2002.SendVitals(client, character);
        Script2002.SendExperience(client, character);
        _characters.Save();
        client.Send(Script2002.Chat($"GM mode: you are level {character.Level}, the maximum.", 8));
        Log.Info($"{character.Name} (account {client.Account}) used @maxlevel: level {character.Level}.");
        return true;
    }

    /// <summary>The game is told the new health, maximum and gold (the purse and the vitals), as <c>@gold</c> does.</summary>
    private void GameMasterChanged(Connection client, SavedCharacter character)
    {
        client.Send(Script2002.Initialize(character));
        Script2002.SendVitals(client, character);
        _positionsChanged = true;
    }
}
