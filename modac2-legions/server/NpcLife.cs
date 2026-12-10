// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// How Kingsland's NPCs come alive, from <c>content/npc-life.json</c> (written for Kingsland; the host can change it): what
/// people say when a player walks up to them or uses them, what the vendors sell and for how much. The 2002 files have no
/// dialogue, vendors or stock for these NPCs, and the reference catalog names 11 vendors without saying what they sold, so
/// the lines and the stock are authored; the stock is only ever items the 2002 game data can show.
/// </summary>
internal sealed class NpcLifeContent
{
    /// <summary>A vendor (by name, as the NPC catalog gives it) and what it sells: <c>weapons:Human</c>, <c>weapons:all</c>,
    /// <c>wearables:Tumerok</c>, <c>wearables:all</c>, <c>jewelry</c> or <c>item:0x47000FDC</c>.</summary>
    internal sealed record Shop(string Vendor, string[] Stock);

    /// <summary>Lines by place: a town's name, or <c>anywhere</c>. <c>{player}</c>, <c>{npc}</c> and <c>{town}</c> are filled in.</summary>
    public Dictionary<string, string[]> Greetings { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string[] VendorGreetings { get; private set; } = [];
    /// <summary>What a vendor says in its shop window (its Quote title, ShopWindowGameplay.cs); <c>{player}</c> and <c>{vendor}</c> are filled in.</summary>
    public string[] ShopQuotes { get; private set; } = [];
    public string[] GiverGreetings { get; private set; } = [];
    /// <summary>What a hunt giver says to someone it has no hunt for yet (too low a level, or the previous hunt unfinished).</summary>
    public string[] GiverNotReady { get; private set; } = [];
    /// <summary>What a resident with no task, stock or story of its own says when used, in turn.</summary>
    public string[] ResidentLines { get; private set; } = [];
    public List<Shop> Shops { get; } = new();
    /// <summary>Gold for one item of a kind: <c>weapon</c>, <c>wearable</c>, <c>jewelry</c>.</summary>
    public Dictionary<string, uint> Prices { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How close a player walks to be greeted, how long before the same person greets again, and the least time between two greetings.</summary>
    public float GreetMetres { get; private set; } = 5;
    public float GreetAgainMinutes { get; private set; } = 10;
    public float GreetGapSeconds { get; private set; } = 12;

    public static readonly NpcLifeContent Empty = new();

    public static NpcLifeContent Parse(string json, Action<string>? problem = null)
    {
        var content = new NpcLifeContent();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        static string[] Lines(JsonElement e) => e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!.Trim()).Where(v => v.Length > 0).ToArray()
            : [];
        if (root.TryGetProperty("greetings", out var greetings) && greetings.ValueKind == JsonValueKind.Object)
            foreach (var place in greetings.EnumerateObject())
            {
                var lines = Lines(place.Value);
                if (lines.Length > 0) content.Greetings[place.Name] = lines;
                else problem?.Invoke($"greetings for '{place.Name}' are left out: they need a list of lines");
            }
        if (root.TryGetProperty("vendorGreetings", out var vendor)) content.VendorGreetings = Lines(vendor);
        if (root.TryGetProperty("shopQuotes", out var quotes)) content.ShopQuotes = Lines(quotes);
        if (root.TryGetProperty("giverGreetings", out var giver)) content.GiverGreetings = Lines(giver);
        if (root.TryGetProperty("giverNotReady", out var notReady)) content.GiverNotReady = Lines(notReady);
        if (root.TryGetProperty("residentLines", out var resident)) content.ResidentLines = Lines(resident);
        if (root.TryGetProperty("shops", out var shops) && shops.ValueKind == JsonValueKind.Array)
            foreach (var shop in shops.EnumerateArray())
            {
                var name = shop.TryGetProperty("vendor", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
                var stock = shop.TryGetProperty("stock", out var s) ? Lines(s).Where(KnownStock).ToArray() : [];
                if (name.Length > 0 && stock.Length > 0) content.Shops.Add(new Shop(name, stock));
                else problem?.Invoke($"shop '{name}' is left out: it needs a vendor name and stock such as \"weapons:Human\" or \"jewelry\"");
            }
        if (root.TryGetProperty("prices", out var prices) && prices.ValueKind == JsonValueKind.Object)
            foreach (var price in prices.EnumerateObject())
            {
                if (price.Value.TryGetUInt32(out var gold) && gold is > 0 and <= 1_000_000) content.Prices[price.Name] = gold;
                else problem?.Invoke($"the price of '{price.Name}' is left out: it needs a whole number of gold from 1 to 1,000,000");
            }
        if (root.TryGetProperty("greetMetres", out var metres) && metres.TryGetSingle(out var m) && m is > 0 and <= 30) content.GreetMetres = m;
        if (root.TryGetProperty("greetAgainMinutes", out var again) && again.TryGetSingle(out var a) && a is >= 0 and <= 1440) content.GreetAgainMinutes = a;
        if (root.TryGetProperty("greetGapSeconds", out var gap) && gap.TryGetSingle(out var g) && g is >= 0 and <= 600) content.GreetGapSeconds = g;
        return content;
    }

    private static bool KnownStock(string spec) =>
        spec.Equals("jewelry", StringComparison.OrdinalIgnoreCase) ||
        spec.StartsWith("item:", StringComparison.OrdinalIgnoreCase) && uint.TryParse(spec[5..].Replace("0x", "", StringComparison.OrdinalIgnoreCase),
            NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ||
        (spec.StartsWith("weapons:", StringComparison.OrdinalIgnoreCase) || spec.StartsWith("wearables:", StringComparison.OrdinalIgnoreCase)) &&
        spec[(spec.IndexOf(':') + 1)..].ToLowerInvariant() is "human" or "lugian" or "tumerok" or "all";

    /// <summary>A line with its blanks filled in.</summary>
    public static string Fill(string line, string player, string npc, string town) =>
        line.Replace("{player}", player).Replace("{npc}", npc).Replace("{town}", town.Length > 0 ? town : "these lands");

    /// <summary>The greetings for a place: the town's own, else the ones for anywhere.</summary>
    public string[] GreetingsFor(string town) =>
        town.Length > 0 && Greetings.TryGetValue(town, out var own) ? own : Greetings.GetValueOrDefault("anywhere") ?? [];

    /// <summary>Horizontal metres between two outdoor positions (a landblock is 160 m).</summary>
    public static float Apart(uint cellA, float xa, float ya, uint cellB, float xb, float yb)
    {
        var dx = xa - xb + ((int)(cellA >> 24) - (int)(cellB >> 24)) * OutdoorGrid.Block;
        var dy = ya - yb + ((int)((cellA >> 16) & 255) - (int)((cellB >> 16) & 255)) * OutdoorGrid.Block;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// The creature kind that stands in for a hunt whose own creatures the 2002 world does not have: of the kinds placed
    /// outdoors, one within five levels of the hunt's level, the one with a placement nearest the hunt's giver; when no kind
    /// is that close in level, the closest in level, again nearest the giver. Returns the kind and that nearest placement.
    /// </summary>
    public static (uint Entity, uint Cell, float X, float Y)? Substitute(uint level, (uint Cell, float X, float Y) giver,
        IEnumerable<(uint Entity, uint Level, uint Cell, float X, float Y)> placements)
    {
        var kinds = placements.Where(p => OutdoorGrid.IsOutdoor(p.Cell) && float.IsFinite(p.X) && float.IsFinite(p.Y))
            .GroupBy(p => p.Entity)
            .Select(g =>
            {
                var nearest = g.MinBy(p => Apart(p.Cell, p.X, p.Y, giver.Cell, giver.X, giver.Y));
                return (g.Key, Gap: (int)Math.Abs((long)g.First().Level - level), Near: nearest, Distance: Apart(nearest.Cell, nearest.X, nearest.Y, giver.Cell, giver.X, giver.Y));
            })
            .ToList();
        if (kinds.Count == 0) return null;
        var close = kinds.Where(k => k.Gap <= 5).ToList();
        var pick = close.Count > 0
            ? close.OrderBy(k => k.Distance).ThenBy(k => k.Key).First()
            : kinds.OrderBy(k => k.Gap).ThenBy(k => k.Distance).ThenBy(k => k.Key).First();
        return (pick.Key, pick.Near.Cell, pick.Near.X, pick.Near.Y);
    }
}
