// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>Kingsland's attributes in play (CharacterAttributes, 0.4.69): their points at every level gained and at entry (for a
/// character made before them), what <c>@attributes</c> tells, and the Examine panel's line (ExaminationGameplay.PersonLines).</summary>
internal sealed partial class GameServer
{
    /// <summary>The points of the levels this character has gained and not yet had them for (5 a level), told to it when it is in
    /// the world; none with MODAC2_CLASSIC_START=1 (the replays).</summary>
    private void RaiseAttributes(Connection? client, SavedCharacter character)
    {
        if (!CharacterAttributes.Enabled || StartingRoll.Classic) return;
        var upTo = character.AttributesUpTo;
        var raised = CharacterAttributes.Grant(character.Attributes, ref upTo, character.Level, Random.Shared);
        character.AttributesUpTo = upTo;
        if (raised.Count == 0) return;
        var summary = string.Join(", ", raised.GroupBy(n => n).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} +{g.Count()}"));
        client?.Send(Script2002.Chat($"Your attributes grow ({summary}): {CharacterAttributes.Line(character.Attributes)}. @attributes says what each does.", 8));
        Log.Info($"{character.Name}'s attributes grow ({summary}) to level {character.Level}: {CharacterAttributes.Line(character.Attributes)}.");
    }

    private bool HandleAttributesCommand(Connection client, string text)
    {
        if (!text.Trim().Equals("@attributes", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } character) return false;
        if (!CharacterAttributes.Enabled)
        {
            client.Send(Script2002.Chat("Attributes are not part of the 2002 game, and Kingsland has switched its own off: a character is its skills, health and vigor.", 8));
            return true;
        }
        client.Send(Script2002.Chat($"Your attributes: {CharacterAttributes.Line(character.Attributes)}. Each level gives 5 points, most often to " +
            "your strongest: " + string.Join("; ", CharacterAttributes.Names.Select(n => $"{n}: {CharacterAttributes.Meaning[n]}")) + ".", 8));
        return true;
    }
}
