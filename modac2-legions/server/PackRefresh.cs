// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

internal sealed partial class GameServer
{
    /// <summary>
    /// The backpack after items were added to it or taken out of it (their objects already created or destroyed): the game's own reset-contents
    /// event (WM_Inventory 0x53, AC2RE ResetContentsCEvt: the pack's segments and the ids it holds), not the whole world-entry message.
    /// The 2002 game was refreshed by sending that whole message again; the Legions game rebuilds its skills, hotbar and quests from it, which
    /// is slow, and it crashed (ac2client.exe+0x30A3F, a read of null with its options object 0x9B on the stack) when the options it holds
    /// were replaced mid-session. Gold, skills, quests and the hotbar still need the full message (Script2002.Initialize).
    /// </summary>
    internal static void RefreshPack(Connection client, SavedCharacter character) => client.Send(Script2002.ContentsEvent(character));
}
