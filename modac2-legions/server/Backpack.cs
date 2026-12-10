// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// The backpack's size (0.4.69, your "add to the inventory bags, a maximum of 250 items each bag"). The 2002 game has one pack for
/// each character (the side-pack list, the first list in Initialize, stays empty: Kingsland has no bags inside the pack), and the
/// game is told its size at every login and inventory refresh (Initialize's capacity word, 42 before). Every way into the pack
/// (loot, purchases, crafting, pickups, the development aids) is refused at this many items, and moves, sales and equips may name
/// any pack position below it.
/// </summary>
internal static class Backpack
{
    public const int Capacity = 250;
}
