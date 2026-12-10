// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// The slayer elixirs (9 December 2026, your "items of slayer potions to work"): the Legions data has a Beetle Slayer Elixir and a Green Wasp Slayer
/// Elixir (entities 0x47000F42 and 0x47000F43, dropped by creatures and named by the Wasp Bane quest), and nothing said what they do, so using
/// one answered "This item's effect is not supported." Drunk, an elixir makes the drinker's blows (weapon, off hand and skills) do
/// <see cref="SlayerBonus"/> times the damage to creatures of its family for <see cref="SlayerSeconds"/>; a second one drunk starts the time again.
/// </summary>
internal sealed partial class GameServer
{
    private const uint BeetleSlayerElixir = 0x47000F42, WaspSlayerElixir = 0x47000F43;
    private const float SlayerSeconds = 600;
    private const double SlayerBonus = 1.5;

    /// <summary>The creature family an elixir is against ("Beetle", "Wasp"), or null when the item is not a slayer elixir.</summary>
    internal static string? SlayerFamilyOf(SavedItem item) => item.Entity switch
    {
        BeetleSlayerElixir => "Beetle",
        WaspSlayerElixir => "Wasp",
        _ => item.Name.EndsWith(" Slayer Elixir", StringComparison.OrdinalIgnoreCase) ? item.Name[..^" Slayer Elixir".Length].Trim().Split(' ')[^1] : null,
    };

    internal static string SlayerText(string family) =>
        $"Double-click to drink: for {SlayerSeconds / 60:0} minutes your blows do {(SlayerBonus - 1) * 100:0}% more damage to every {family.ToLowerInvariant()}.";

    /// <summary>Drinks a slayer elixir; false when the item is not one.</summary>
    private bool UseSlayerElixir(Connection client, SavedCharacter character, SavedItem item)
    {
        if (SlayerFamilyOf(item) is not { } family) return false;
        client.SlayerFamily = family; client.SlayerUntil = Elapsed + SlayerSeconds;
        if (item.Quantity > 1) { item.Quantity--; client.Send(Script2002.Item(character, item)); }
        else
        {
            character.Items.Remove(item);
            client.Send(Script2002.ItemRemoved(item.Id));
            client.Send(DestroyObject(item.Id, item.InstanceFor(character)));
        }
        _characters.Save();
        RefreshPack(client, character);
        client.Send(Script2002.Chat($"You drink the {item.Name}: for {SlayerSeconds / 60:0} minutes your blows do {(SlayerBonus - 1) * 100:0}% more damage to every {family.ToLowerInvariant()}.", 8));
        return true;
    }

    /// <summary>The damage factor the drinker's slayer elixir gives against this creature (1 when none is working or the creature is not of its family).</summary>
    private double SlayerFactor(Connection? client, WorldActor actor)
    {
        if (client is null || client.SlayerUntil <= 0) return 1;
        if (Elapsed >= client.SlayerUntil)
        {
            client.SlayerUntil = 0;
            client.Send(Script2002.Chat($"The {client.SlayerFamily} slayer elixir wears off.", 8));
            return 1;
        }
        return actor.Name.Contains(client.SlayerFamily, StringComparison.OrdinalIgnoreCase) ? SlayerBonus : 1;
    }
}
