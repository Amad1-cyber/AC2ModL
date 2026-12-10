// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// A line a character says: a chat command (@tp, @item, @die, ...) or words heard within 180 m. The game's say request
/// (0x82050006) comes here, and so does the host's <c>as CHARACTER TEXT</c> on a development world (0.4.66, the real-game check:
/// tools\RealGameCheck drives a character in the real 2002 game through the server's console, as if it had typed the line).
/// </summary>
internal sealed partial class GameServer
{
    private void Say(Connection client, SavedCharacter character, string text)
    {
        if (HandleIncursionCommand(client, text) || HandleMusicCommand(client, text) || HandleEmoteCommand(client, text) || HandleEffectsCommand(client, text) || HandleAttributesCommand(client, text) || HandleChatCommand(client, text) || HandleConversationCommand(client, text) || HandleFellowshipCommand(client, text) ||
            HandlePvpCommand(client, text) || HandleKingdomSkillCommand(client, text) || HandleSocietyCommand(client, text) || HandleTradeCommand(client, text) || HandleManualCommand(client, text) || HandleSalvageCommand(client, text) || HandleMineCommand(client, text) || HandleGatherCommand(client, text) || HandleVocationCommand(client, text) || HandleTrainerCommand(client, text) || HandleDuelCommand(client, text) ||
            HandleGlyphCommand(client, text) || HandleLiveCommand(client, text) || HandleObjectiveCommand(client, text) || HandleAdminCommand(client, text) || HandleGameMasterCommand(client, text) || HandleQuickslotsCommand(client, text) || HandleQuestCommand(client, text) || HandleBenchCommand(client, text) || HandleCraftCommand(client, text) ||
            HandlePlayerCommand(client, text) || HandleNpcCommand(client, text) || HandleDungeonCommand(client, text) || HandleFriendsCommand(client, text) || HandleTelepathyCommand(client, text) || HandleMeetCommand(client, text) || HandleExamineStyleCommand(client, text) || HandleTrophyCommand(client, text) || HandleBodyPartsCommand(client, text) ||
            HandleTeleportCommand(client, text) || HandleDevCommand(client, text) || HandleShopCommand(client, text)) return;
        // Say uses the scene's 180 m radius; tells remain available across the world.
        foreach (var other in _clients.Values.Where(c => c.Playing is { } listener &&
                     (c == client || c.SceneReady && WorldPopulation.SightDistance(Position(character), Position(listener)) <= 180)))
            other.Send(Script2002.Chat($"{character.Name} says, \"{text}\"", 0x10));
        Log.Info($"Chat: {character.Name}: {text}");
    }

    /// <summary>
    /// <c>as CHARACTER TEXT</c> (development worlds only, from the host's own console): the online character says TEXT as if its
    /// player had typed it. The real-game check uses it to drive a test character in the real game; a world without --dev
    /// refuses it, so the live world's characters cannot be made to say or do anything.
    /// </summary>
    private void HostAs(string argument)
    {
        if (!_devCommands) { Log.Info("Host: as is for development worlds (--dev) only."); return; }
        var space = argument.IndexOf(' ');
        if (space <= 0) { Log.Info("Host: as CHARACTER TEXT"); return; }
        if (OnlineNamed(argument[..space]) is not { Playing: { } character } client) return;
        var text = argument[(space + 1)..].Trim();
        Log.Info($"Host: {character.Name} says \"{text}\" (development world).");
        Say(client, character, text);
    }
}
