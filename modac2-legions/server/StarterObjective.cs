// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// The Empyrean's and the Drudge's first objective (your "the Empyrean starts with no objective"). A new Human arrives in Arwic among the
/// trainers and quest givers of Kingsland; the Legions races arrive in their own homelands (Appearance.cs), where this world has no one
/// to speak to and nothing to hunt, so their journal was empty and nothing said what to do. Now their journal opens with a quest that
/// says what to do and how: <c>@arwic</c> carries them to the Arwic start area, which completes it.
/// </summary>
internal sealed partial class GameServer
{
    private const uint StarterQuestId = 0x7E570001;

    private static (string Title, string Text)? StarterQuestText(SpeciesType species) => species switch
    {
        SpeciesType.Empyrean => ("The Empyrean Awakens",
            "Your people's homeland lies quiet, and no one here has a task for you. Your Thrust, Strike and Prism techniques are on your quickslot bar, " +
            "and your Skills window lists what else you know.\n\nOBJECTIVE: travel to Arwic, where Kingsland's trainers, vendors and quest givers gather. " +
            "Say @arwic in chat and you are carried there."),
        SpeciesType.Drudge => ("The Drudge Crawls Out",
            "The Drudge holds are no place for a newcomer to earn a name. Your Whack and your auto-attacks are on your quickslot bar, " +
            "and your Skills window lists what else you know.\n\nOBJECTIVE: travel to Arwic, where Kingsland's trainers, vendors and quest givers gather. " +
            "Say @arwic in chat and you are carried there."),
        _ => null
    };

    /// <summary>At world entry: the starter quest, once, in the journal of an Empyrean or a Drudge who has not made the journey.</summary>
    private void GiveStarterObjective(SavedCharacter character)
    {
        if (StarterQuestText(character.Species) is not { } quest || character.QuestJournal.ContainsKey(StarterQuestId)) return;
        character.QuestJournal[StarterQuestId] = new SavedQuestJournal
        { Id = StarterQuestId, Title = quest.Title, Text = quest.Text, Status = 0x10000000, Phase = 1, StartedAt = DateTimeOffset.UtcNow };
        _characters.Save();
    }

    /// <summary><c>@arwic</c>: to the Arwic start area; the starter quest, if the character has it, is done.</summary>
    private void TravelToArwic(Connection client)
    {
        var character = client.Playing!;
        if (_world is null || character.Health == 0) { client.Send(Script2002.Chat("You must be alive to travel.")); return; }
        var from = Position(character);
        if (WorldPopulation.Distance(from, StartArea.Spawn) is var far && float.IsFinite(far) && far < 200)
        { client.Send(Script2002.Chat("You are in Arwic already.")); return; }
        var arrival = StartArea.Spawn;
        Relocate(client, _world.Population.Surfaces.NearestGround(arrival) ?? arrival);
        client.Send(Script2002.Chat("You travel to Arwic. Its trainers, vendors and quest givers stand about the first spawn.", 8));
        if (character.QuestJournal.TryGetValue(StarterQuestId, out var entry) && entry.Status != 0x30000000)
        {
            entry.Status = 0x30000000; entry.DoneAt = DateTimeOffset.UtcNow;
            entry.Text = "You made the journey to Arwic.\n\n" + (StarterQuestText(character.Species)?.Text ?? "");
            client.Send(QuestJournalWire.Update(entry, 0x30000000));
            _characters.Save();
        }
    }
}
