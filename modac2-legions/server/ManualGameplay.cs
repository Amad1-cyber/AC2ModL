// SPDX-License-Identifier: AGPL-3.0-only
using MODAC2.UI;

namespace MODAC2.Server;

/// <summary>
/// The Beginner's Manual (0.4.75, your "when a player starts his or her character creation, let the player start with a manual, that is
/// opened and all keys are shown in the manual parchment image, a "Beginners manual""): every key the 2002 game binds, read from its own
/// key maps (ui/BeginnersManualText.cs). Every new character starts with it in the pack (the kit, StartingKitGameplay.cs), attuned; a
/// character made before 0.4.75 is given one at its next entry. It opens by itself at the first arrival (its first three sections in
/// the chat, and where the rest is); double-clicking it, or <c>@manual</c>, shows it whole; examining it (E) shows it whole on the
/// Examine panel, the game's own page. MOD-AC2S and the Player draw it on a parchment (ui/BeginnersManualForm.cs).
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>The game's own white scroll with its ribbon: the manual's parchment in the pack.</summary>
    private const uint ManualIcon = 0x4100531E;
    // The manual is drawn as the Runic Talisman, as glyphs and quest items are (VaultGlyphs.GlyphEntity; InventoryGameplay.HydrateItems
    // keeps it unworn): a definition no material, stack or recipe shares. (The first try lent it the Pyreal Mote's, a crafting material:
    // bought Pyreal Motes stacked onto it.)
    private const string ManualWords = "A parchment of every key of the game. Double-click it, examine it (E), or say @manual.";

    internal static bool IsManual(SavedItem item) => item.Authored && item.Name == BeginnersManualText.Title;

    /// <summary>A Beginner's Manual for this character's pack, attuned; null if the installed data lacks the definition it borrows.</summary>
    private SavedItem? NewManual(SavedCharacter character) =>
        _world?.Population.Glyphs.Template is { } basis
            ? new SavedItem { Id = NextCharacterItemId(character), Entity = VaultGlyphs.GlyphEntity, Visual = basis.Visual, Name = BeginnersManualText.Title,
                              Icon = ManualIcon, Authored = true, Bonded = true, Quantity = 1, Text = ManualWords }
            : null;

    /// <summary>A character made before 0.4.75 gets its manual once (at the entry; the arrival shows it). Not with the replays'
    /// classic start (StartingRoll.Classic), the pack from before the manual, whose checks count its items and their bag order.</summary>
    private void GiveManualOnce(Connection client, SavedCharacter character)
    {
        if (character.ManualGiven || StartingRoll.Classic) return;
        character.ManualGiven = true;
        if (character.Items.Any(IsManual)) return;
        if (character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity || NewManual(character) is not { } manual) return;
        character.Items.Add(manual);
        client.ManualOnArrival = true;
        Log.Info($"{character.Name} is given a Beginner's Manual.");
    }

    /// <summary>The manual in the chat: whole (a double-click, @manual), or its first three sections and where the rest is (the arrival).</summary>
    private void ShowManual(Connection client, bool whole)
    {
        client.Send(Script2002.Chat($"{BeginnersManualText.Title}: {BeginnersManualText.Subtitle}.", 8));
        foreach (var row in whole ? BeginnersManualText.SectionRows() : BeginnersManualText.SectionRows().Take(3))
            client.Send(Script2002.Chat(row, 8));
        if (!whole)
            client.Send(Script2002.Chat("The rest (windows, talking, the camera) is in your Beginner's Manual: double-click it in your pack, examine it (E), or say @manual.", 8));
    }

    /// <summary>@manual: the manual whole; a lost one is replaced.</summary>
    private bool HandleManualCommand(Connection client, string text)
    {
        if (!text.Trim().Equals("@manual", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } who) return false;
        ShowManual(client, whole: true);
        if (!who.Items.Any(IsManual) && who.Items.Count(i => i.Equipped == 0) < Backpack.Capacity && NewManual(who) is { } manual)
        {
            who.Items.Add(manual); _characters.Save();
            client.Send(Script2002.Item(who, manual)); RefreshPack(client, who);
            client.Send(Script2002.Chat("A Beginner's Manual is put in your backpack.", 8));
        }
        return true;
    }
}
