// SPDX-License-Identifier: AGPL-3.0-only
// The consumed-item call follows Pyrealium's recovered item-services profile.
namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private const uint HealthPotionDefinition = 0x47001745;
    private const uint HealthPotionVisual = 0x1F000E3F;
    private const uint HealthPotionRecovery = 25;
    private const float HealthPotionCooldown = 5;

    private void UseInventoryItem(Connection client, ulong id, ulong target)
    {
        if (client.Playing is not { } character || character.Health == 0)
        { client.Send(Script2002.Chat("You must be alive to use an item.")); return; }
        var item = character.Items.FirstOrDefault(item => item.Id == id);
        if (item is null)
        { client.Send(Script2002.Chat("That item is not in your backpack.")); return; }
        if (IsSalvagingKit(item)) { UseSalvagingKit(client, character, item, target); return; }
        // The Old Cragstone Excavation's seal fragments, seal and blueprints, double-clicked or used on something (CragstoneExcavation.cs).
        if (UseExcavationItem(client, character, item)) return;
        if (target != 0)
        { client.Send(Script2002.Chat("This item only supports use on yourself.")); return; }
        if (IsManual(item)) { ShowManual(client, whole: true); return; } // the Beginner's Manual, read (ManualGameplay.cs)
        if (IsDeathSigil(item))
        { client.Send(Script2002.Chat("Keep the Death Sigil in your pack. One is consumed automatically when you die, protecting your equipment and vitae.", 8)); return; }
        if (item.Quest != 0 && _world?.Population.HuntQuests.FirstOrDefault(q => q.Id == item.Quest) is { Kind: QuestGoal.Delivery } courier)
        {
            client.Send(Script2002.Chat(item.Quest >> 24 == 0x4D
                ? $"Deliver {item.Name} to {courier.ReceiverName}; double-click the recipient while nearby. @couriers shows your route."
                : $"Take {item.Name} to the {courier.ReceiverName} and double-click it there. @quests says where your quests lead.", 8));
            return;
        }
        // Double-clicking something worn takes it off, into the pack (0.4.39, your "moving equipment back to inventory"): the
        // same unequip the game's own drag asks for, with the same acknowledgement, so the pack and the paperdoll follow.
        if (item.Equipped != 0)
        {
            var packCount = character.Items.Count(candidate => candidate.Equipped == 0);
            if (packCount >= PackRoom) { client.Send(Script2002.Chat("Your backpack is full: make room to take that off.")); return; }
            ChangeEquipment(client, new EquipmentRequest(false, character.Id, item.Id, item.Equipped, EquipmentRequest.AppendToPack));
            return;
        }
        if (item.Requirements.Refusal(character) is { } requirementError)
        { client.Send(Script2002.Chat(requirementError)); return; }
        // Double-clicking a weapon in the pack sends a use request, not an equip request: using a main-hand or off-hand
        // weapon wields it (in the main hand when it fits there), swapping with whatever is held, as the equip request does.
        if ((item.Mask & 0xC0) != 0)
        {
            var slot = (item.Mask & 0x40) != 0 ? 0x40u : 0x80u;
            var bagIndex = character.Items.Where(candidate => candidate.Equipped == 0).ToList().IndexOf(item);
            ChangeEquipment(client, new EquipmentRequest(true, character.Id, item.Id, slot, (uint)bagIndex));
            return;
        }
        // Clothing, armour and jewelry: wear it, in a free slot it fits or else the one it prefers.
        var wornSlots = character.Items.Aggregate(0u, (mask, other) => mask | other.Equipped);
        if (Apparel.DefaultSlot(item.Mask, item.Preferred, wornSlots) is var apparelSlot and not 0)
        {
            var bagIndex = character.Items.Where(candidate => candidate.Equipped == 0).ToList().IndexOf(item);
            ChangeEquipment(client, new EquipmentRequest(true, character.Id, item.Id, apparelSlot, (uint)bagIndex));
            return;
        }
        // Kingsland's consumables (draughts, kits, meals: content/consumables.json), drawn as the health potion.
        if (UseSlayerElixir(client, character, item)) return; // the slayer elixirs (SlayerGameplay.cs)
        if (UseConsumable(client, character, item)) return;
        if (item.Entity != HealthPotionDefinition || item.Visual != HealthPotionVisual || item.Mask != 0)
        { client.Send(Script2002.Chat("This item's effect is not supported.")); return; }
        if (Elapsed < client.NextPotionUse)
        { client.Send(Script2002.Chat("Wait before using another health potion.")); return; }
        // The potion's 25 health in the game's own units, on Kingsland's curve at the drinker's level (3 at level 1: KingslandScale).
        var recovered = Math.Min(KingslandScale.Health(HealthPotionRecovery, character.Level), character.HealthCap - Math.Min(character.Health, character.HealthCap));
        if (recovered == 0)
        { client.Send(Script2002.Chat("Your health is already full.")); return; }

        character.Health += recovered;
        ShowPlayerDamage(client, character.Id, (int)recovered); // floats "+N" over the drinker
        RemoveUsedItem(client, character, item);
        client.NextPotionUse = Elapsed + HealthPotionCooldown;
        _characters.Save();
        Script2002.SendVitals(client, character);
        client.Send(Script2002.Chat($"You recover {recovered} health.", 8));
    }
}
