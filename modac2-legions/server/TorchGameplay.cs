// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Torches for the dark (1 December 2026, your "the hovel is very dark, it must be lit enough to see, or the need of a torch to go
/// through it"). The 2002 dungeons have no light of their own: the game's data gives a cave no lamps, and the one thing that lights
/// the way is the Torch (the game's own item, 0x47001274, drawn with its own flame and a light that goes with whoever holds it).
/// Entering a dungeon by a portal (or anywhere else that puts a character in one) hands over a torch when there is none in the
/// pack or in a hand, and holds it in a free hand; <c>@torch</c> does the same anywhere.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>The game's Torch: a one-handed item with a lit flame (visual 0x1F000409).</summary>
    internal const uint TorchEntity = 0x47001274;

    private static bool CarriesTorch(SavedCharacter character) => character.Items.Any(item => item.Entity == TorchEntity);

    /// <summary>Whether the character is standing inside one of the world's dungeons (a room of a landblock that has a portal).</summary>
    private bool InDungeon(SavedCharacter character) =>
        _world is not null && OutdoorGrid.IsIndoor(Position(character).Cell) &&
        _world.Population.DungeonList.Any(d => d.Landblock == Position(character).Cell >> 16);

    /// <summary>
    /// The torch in a free hand: the off hand when nothing is in it and nothing held keeps it free (a two-handed weapon, a shield),
    /// else the main hand when it is empty; 0 when both hands are in use.
    /// </summary>
    private static uint FreeHandFor(SavedCharacter character, SavedItem torch)
    {
        var held = character.Items.Where(i => i.Equipped is 0x40 or 0x80).ToList();
        if ((torch.Mask & 0x80) != 0 && held.All(i => i.Equipped != 0x80 && (i.Precluded & 0x80) == 0)) return 0x80;
        if ((torch.Mask & 0x40) != 0 && held.All(i => i.Equipped != 0x40 && (i.Precluded & 0x40) == 0)) return 0x40;
        return 0;
    }

    /// <summary>
    /// Gives the character a torch when they have none and holds it in a free hand. <paramref name="why"/> is what the character is
    /// told it is for (the dungeon's name, or null for @torch); nothing is said when a torch is already held.
    /// </summary>
    private void LendTorch(Connection client, SavedCharacter character, string? why)
    {
        if (_world is null || !_world.Population.ItemTemplates.TryGetValue(TorchEntity, out var template))
        { if (why is null) client.Send(Script2002.Chat("This world has no torch to give.")); return; }
        var torch = character.Items.FirstOrDefault(i => i.Entity == TorchEntity && i.Equipped != 0);
        if (torch is not null)
        {
            if (why is null) client.Send(Script2002.Chat("Your torch is already lit in your hand.", 8));
            return;
        }
        var gave = false;
        torch = character.Items.FirstOrDefault(i => i.Entity == TorchEntity);
        if (torch is null)
        {
            if (character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity)
            { client.Send(Script2002.Chat("Your backpack is full: make room for a torch.")); return; }
            torch = GiveItem(client, character, template);
            _characters.Save();
            gave = true;
        }
        var hand = FreeHandFor(character, torch);
        var where = why is null ? "" : $"It is pitch dark in {why}. ";
        if (hand == 0)
        {
            client.Send(Script2002.Chat($"{where}{(gave ? "A torch hangs by the way in, and you take it. " : "")}Both your hands are full: put a weapon or shield away " +
                                        "and double-click the torch to hold it up and see.", 8));
            return;
        }
        var bagIndex = (uint)character.Items.Where(i => i.Equipped == 0).ToList().IndexOf(torch);
        if (!ChangeEquipment(client, new EquipmentRequest(true, character.Id, torch.Id, hand, bagIndex))) return;
        client.Send(Script2002.Chat($"{where}{(gave ? "A torch hangs by the way in: you take it and light it. " : "You light your torch. ")}" +
                                    $"It burns in your {(hand == 0x80 ? "left" : "right")} hand; double-click it to put it out, or @torch to take another.", 8));
    }

    /// <summary>Each scene a character finishes drawing: in a dungeon they hold a torch (it is dark there).</summary>
    private void LendTorchInDungeon(Connection client, SavedCharacter character)
    {
        if (!InDungeon(character) || character.Health == 0) return;
        var block = Position(character).Cell >> 16;
        var name = _world!.Population.DungeonList.FirstOrDefault(d => d.Landblock == block)?.Name ?? "here";
        LendTorch(client, character, name);
    }
}
