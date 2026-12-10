// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// The armsmonger at Arwic (0.4.69, content/holy-arms.json): every kind of weapon a player can hold, each in a holy and an unholy
/// make, at a few coins, attuned and bonded to whoever buys it. Each make is an offer of its own (a definition of the game's
/// weapon under Kingsland's name and words, as the consumables are), bought through the vendors' own @shop and @buy; the bond
/// comes with the purchase (MerchantGameplay: the offer's Bonded).
/// </summary>
internal sealed partial class GameServer
{
    private const uint HolyArmsOfferBase = 0x4F000400;

    /// <summary>The armsmongers placed (their actors), kept out of the game's own quests (RetailQuestGameplay.cs): living by Arwic's
    /// centre, Amekin was given 23 of them, and a double-click handed out the next quest instead of opening his shop.</summary>
    private readonly HashSet<ulong> _armsmongers = new();

    private void ActivateHolyArms()
    {
        if (_world is null) return;
        var path = Path.Combine(AppContext.BaseDirectory, "content", "holy-arms.json");
        if (!File.Exists(path)) return;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            var vendorNames = root.TryGetProperty("vendors", out var many) ? many.EnumerateArray().Select(v => v.GetString() ?? "").Where(v => v.Length > 0).ToList()
                : [root.GetProperty("vendor").GetString() ?? ""];
            var price = Math.Clamp(root.TryGetProperty("price", out var p) ? p.GetDouble() : 5, 1, 1_000_000);
            var holyText = root.TryGetProperty("holy", out var h) ? h.GetString() ?? "" : "";
            var unholyText = root.TryGetProperty("unholy", out var u) ? u.GetString() ?? "" : "";
            var vendors = _world.Population.Actors.Values.Where(a => a.IsNpc && vendorNames.Any(n => NpcPopulation.Plain(a.Name).Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
            // Not an error: an update's people are placed at the world's first start after it arrives (a world whose clock has not
            // reached it, the replays', has none of them yet).
            foreach (var missing in vendorNames.Where(n => vendors.All(v => !NpcPopulation.Plain(v.Name).Equals(n, StringComparison.OrdinalIgnoreCase))))
                Log.Info($"Holy arms: no person named {missing} is placed yet (content/updates.json), so {missing} sells nothing.");
            if (vendors.Count == 0) return;
            foreach (var vendor in vendors) _armsmongers.Add(vendor.Id);
            var vendorName = string.Join(", ", vendors.Select(v => $"{v.Name} (cell 0x{v.At.Cell:X8})"));
            var index = 0u; var made = new List<string>();
            foreach (var row in root.GetProperty("weapons").EnumerateArray())
            {
                var entity = Convert.ToUInt32((row.GetProperty("entity").GetString() ?? "0").Replace("0x", ""), 16);
                if (!_world.Population.ItemTemplates.TryGetValue(entity, out var weapon) || (weapon.Mask & 0xC0) == 0)
                { Log.Warn($"Holy arms: 0x{entity:X8} is not a weapon this game's data can show; left out."); continue; }
                foreach (var (make, text) in new[] { ("Holy", holyText), ("Unholy", unholyText) })
                {
                    var offer = HolyArmsOfferBase + index++;
                    var name = $"{make} {weapon.Name}";
                    var template = new SavedItem { Entity = weapon.Entity, Visual = weapon.Visual, Implement = weapon.Implement, Mask = weapon.Mask, Hand = weapon.Hand, Name = name };
                    template.TakeDefinitionFrom(weapon);
                    template.Name = name; template.Authored = true; template.Bonded = true;
                    template.Text = text.Replace("{weapon}", name);
                    _world.Population.ItemTemplates[offer] = template;
                    foreach (var vendor in vendors) vendor.StoreOffers.Add(new StoreOffer(offer, price, name));
                }
                made.Add(weapon.Name);
            }
            foreach (var vendor in vendors) vendor.Description = "An armsmonger: every kind of weapon in a holy and an unholy make, bonded to its buyer. Double-click to see them.";
            Log.Info($"Holy arms: {vendorName} sells {index} weapons at {price:0} gold, a holy and an unholy {string.Join(", ", made)}, each bonded to its buyer.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException or FormatException)
        { Log.Warn($"Holy arms could not be loaded: {ex.Message}"); }
    }
}
