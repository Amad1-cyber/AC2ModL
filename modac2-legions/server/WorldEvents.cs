// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's world events and storyline, from <c>content/events.json</c>. The 2002 game files have no world events, no
/// invasions and no monthly chapters (the historical ones ran on the live servers), so all of this is Kingsland's own,
/// written for it and kept in one file the host can edit: towns that can be raided, how often raids and roaming bosses come,
/// how strong a boss is, and the chapters of the storyline with the date each one starts.
/// </summary>
internal sealed class WorldEventsContent
{
    internal sealed record Town(string Name, uint Cell, float X, float Y, float Z);
    /// <summary>Raids; <paramref name="GatherSeconds"/>: how long the raiders stand gathered outside the town before they march in.</summary>
    internal sealed record RaidRules(float EveryMinutes, float FirstAfterMinutes, float LastsMinutes, int Raiders, float NearbyMetres,
        float ApproachFrom, float ApproachTo, float GatherSeconds = 3);
    internal sealed record BossRules(float EveryMinutes, float FirstAfterMinutes, float LastsMinutes, float WithinMetres, float Health,
        float Damage, uint Levels, float Experience, float Scale, float RoamMetres, float RoamSeconds, string Title);
    internal sealed record Chapter(int Number, DateOnly Starts, string Title, string Text);

    public List<Town> Towns { get; } = new();
    public RaidRules? Raids { get; private set; }
    public BossRules? Bosses { get; private set; }
    public List<Chapter> Chapters { get; } = new();

    public static readonly WorldEventsContent Empty = new();

    /// <summary>Reads the content file; a malformed part is left out rather than guessed (an error says which).</summary>
    public static WorldEventsContent Parse(string json, Action<string>? problem = null)
    {
        var content = new WorldEventsContent();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        static float F(JsonElement e, string key, float fallback) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f) ? f : fallback;
        static string S(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        if (root.TryGetProperty("towns", out var towns))
            foreach (var t in towns.EnumerateArray())
            {
                var cellText = S(t, "cell").Replace("0x", "", StringComparison.OrdinalIgnoreCase);
                if (S(t, "name") is { Length: > 0 } name && uint.TryParse(cellText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cell) &&
                    OutdoorGrid.IsOutdoor(cell))
                    content.Towns.Add(new Town(name, cell, F(t, "x", float.NaN), F(t, "y", float.NaN), F(t, "z", float.NaN)));
                else problem?.Invoke($"town '{S(t, "name")}' is left out: it needs a name and an outdoor cell");
            }
        foreach (var t in content.Towns.Where(t => !float.IsFinite(t.X) || !float.IsFinite(t.Y) || !float.IsFinite(t.Z)).ToList())
        {
            problem?.Invoke($"town '{t.Name}' is left out: it needs x, y and z");
            content.Towns.Remove(t);
        }
        if (root.TryGetProperty("raids", out var raids))
            content.Raids = new RaidRules(Math.Max(1, F(raids, "everyMinutes", 120)), Math.Max(0, F(raids, "firstAfterMinutes", 15)),
                Math.Max(1, F(raids, "lastsMinutes", 20)), Math.Clamp((int)F(raids, "raiders", 5), 1, 20), Math.Max(50, F(raids, "nearbyMetres", 600)),
                Math.Max(5, F(raids, "approachFromMetres", 40)), Math.Max(10, F(raids, "approachToMetres", 140)),
                Math.Clamp(F(raids, "gatherSeconds", 3), 0, 120));
        if (root.TryGetProperty("bosses", out var bosses))
            content.Bosses = new BossRules(Math.Max(1, F(bosses, "everyMinutes", 120)), Math.Max(0, F(bosses, "firstAfterMinutes", 75)),
                Math.Max(1, F(bosses, "lastsMinutes", 30)), Math.Max(100, F(bosses, "withinMetres", 2000)), Math.Clamp(F(bosses, "health", 5), 1, 50),
                Math.Clamp(F(bosses, "damage", 2), 1, 10), (uint)Math.Clamp(F(bosses, "levels", 5), 0, 50), Math.Clamp(F(bosses, "experience", 5), 1, 50),
                Math.Clamp(F(bosses, "scale", 1.5f), 1, 3), Math.Max(0, F(bosses, "roamMetres", 60)), Math.Max(5, F(bosses, "roamSeconds", 20)),
                S(bosses, "title") is { Length: > 0 } title ? title : "Dread");
        if (root.TryGetProperty("chapters", out var chapters))
            foreach (var c in chapters.EnumerateArray())
            {
                if (DateOnly.TryParseExact(S(c, "starts"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var starts) &&
                    S(c, "title") is { Length: > 0 } title && S(c, "text") is { Length: > 0 } text)
                    content.Chapters.Add(new Chapter(content.Chapters.Count + 1, starts, title, text));
                else problem?.Invoke($"chapter {content.Chapters.Count + 1} is left out: it needs a start date (yyyy-mm-dd), a title and a text");
            }
        content.Chapters.Sort((a, b) => a.Starts.CompareTo(b.Starts));
        for (var i = 0; i < content.Chapters.Count; i++) content.Chapters[i] = content.Chapters[i] with { Number = i + 1 };
        return content;
    }

    /// <summary>The chapter in force on <paramref name="today"/>: the latest one that has started, or null before the first.</summary>
    public Chapter? Current(DateOnly today) => Chapters.LastOrDefault(chapter => chapter.Starts <= today);

    /// <summary>The next chapter after the current one, if one is written.</summary>
    public Chapter? Next(DateOnly today) => Chapters.FirstOrDefault(chapter => chapter.Starts > today);

    /// <summary>"north-east" and the like, for a step of (dx east, dy north) metres.</summary>
    public static string Compass(float dx, float dy)
    {
        var degrees = (Math.Atan2(dx, dy) * 180 / Math.PI + 360) % 360;
        string[] names = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
        return names[(int)Math.Round(degrees / 45) % 8];
    }

    /// <summary>A plural for an announcement: "Drudge Robbers", "Brave Crawlspace Vermin", "Cutter Beetles".</summary>
    public static string Plural(string name)
    {
        if (name.Length < 2) return name + "s";
        var lower = name.ToLowerInvariant();
        if (lower.EndsWith("vermin") || lower.EndsWith("fish") || lower.EndsWith("sheep") || lower.EndsWith("deer") || lower.EndsWith("folk")) return name;
        if (lower.EndsWith("man")) return name[..^3] + (char.IsUpper(name[^3]) ? "Men" : "men");
        if (lower.EndsWith('y') && !"aeiou".Contains(lower[^2])) return name[..^1] + "ies";
        if (lower.EndsWith('s') || lower.EndsWith('x') || lower.EndsWith("ch") || lower.EndsWith("sh")) return name + "es";
        return name + "s";
    }

    /// <summary>A rough location for an announcement: "about 1.2 km north-east of Arwic", "near Arwic" within 150 m.</summary>
    public static string Roughly(float dx, float dy, string town)
    {
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance < 150) return $"near {town}";
        // Rounded to 100 m first, so 999.9 m reads "1.0 km", not "1000 m".
        var hundreds = Math.Round(distance / 100, MidpointRounding.AwayFromZero) * 100;
        var far = hundreds >= 1000 ? $"{distance / 1000:0.0} km" : $"{hundreds:0} m";
        return $"about {far} {Compass(dx, dy)} of {town}";
    }
}
