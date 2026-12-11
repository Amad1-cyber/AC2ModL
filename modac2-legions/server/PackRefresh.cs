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

    /// <summary>How long a used-up item's object stays in the game after it left the pack's list (<see cref="RemoveUsedItem"/>).</summary>
    private const float UsedItemSeconds = 2;

    /// <summary>
    /// An item used up from the pack (the last of a draught, an elixir, a potion: engine 1.0.9.234, your "using items refreshes the game
    /// inventory"). The game is told it left the pack (WM_Inventory 0x58, DiscreteDestroyContainedItem) while its object still exists:
    /// the 7160 handler (CContainer::RecvCEvt_DiscreteDestroyContainedItem) looks the object up first and gives up ("Couldn't find item
    /// on this client") when it is gone, so the object is destroyed a little later (<see cref="TickUsedItems"/>), and the use's own
    /// answer (Script2002.ItemUsed, sent after the use) still names an object the game has. Until then the object went at once and the
    /// whole pack was reset after it (ResetContents), which redrew every slot, with an hourglass on each item still loading.
    /// </summary>
    private void RemoveUsedItem(Connection client, SavedCharacter character, SavedItem item)
    {
        character.Items.Remove(item);
        client.Send(Script2002.ItemRemoved(item.Id));
        client.UsedItemDestroyAt[item.Id] = (Elapsed + UsedItemSeconds, item.InstanceFor(character));
    }

    /// <summary>Destroys the used-up items whose moment has come (<see cref="RemoveUsedItem"/>).</summary>
    private static void TickUsedItems(Connection client, float elapsed)
    {
        foreach (var (id, (at, instance)) in client.UsedItemDestroyAt.ToArray())
            if (elapsed >= at) { client.UsedItemDestroyAt.Remove(id); client.Send(DestroyObject(id, instance)); }
    }
}
