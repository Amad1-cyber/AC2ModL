using System.Globalization;
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// Kingsland's rules for fights between players (<c>content/pvp.json</c>, edited by the host). The 2002 game has no PvP rules of
/// its own to follow. <see cref="Rule"/>: Duels = only duels both players agree to; Kingdoms = also members of different
/// kingdoms inside a conflict zone; Free = anyone inside a conflict zone; Full = anyone anywhere outside the safe zones. In a
/// safe zone (around a town) players fight only in agreed duels. Contested conflict zones can be taken by a kingdom.
/// </summary>
internal sealed class PvpRules
{
    public enum Kind { Duels, Kingdoms, Free, Full }

    internal sealed record Zone(string Name, uint Cell, float X, float Y, float Metres, bool Contested, float Z = 0);

    public Kind Rule { get; private set; } = Kind.Duels;
    public List<Zone> SafeZones { get; } = new();
    public List<Zone> ConflictZones { get; } = new();
    /// <summary>How long a kingdom's members must hold a contested zone alone to take it.</summary>
    public float ClaimSeconds { get; private set; } = 60;
    /// <summary>Taken: each of its members online gains this share of their level's experience span.</summary>
    public float ClaimRewardPercent { get; private set; } = 5;

    public static PvpRules Load(string path, IReadOnlyList<WorldEventsContent.Town> towns, Action<string> problem)
    {
        var rules = new PvpRules();
        if (!File.Exists(path)) return rules;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            rules.Rule = (Text(root, "rule") ?? "duels").ToLowerInvariant() switch
            {
                "kingdoms" => Kind.Kingdoms, "free" => Kind.Free, "full" => Kind.Full, "duels" => Kind.Duels,
                var other => Unknown(other)
            };
            rules.ClaimSeconds = Math.Clamp(Number(root, "claimSeconds", 60), 10, 3600);
            rules.ClaimRewardPercent = Math.Clamp(Number(root, "claimRewardPercent", 5), 0, 100);
            WorldEventsContent.Town? TownNamed(string? name) =>
                towns.FirstOrDefault(t => t.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase));
            if (root.TryGetProperty("safeZones", out var safe))
                foreach (var z in safe.EnumerateArray())
                {
                    if (TownNamed(Text(z, "town")) is not { } town) { problem($"a safe zone names a town events.json does not have ({Text(z, "town")})"); continue; }
                    rules.SafeZones.Add(new Zone(town.Name, town.Cell, town.X, town.Y, Math.Clamp(Number(z, "metres", 120), 10, 2000), false, town.Z));
                }
            if (root.TryGetProperty("conflictZones", out var conflict))
                foreach (var z in conflict.EnumerateArray())
                {
                    var name = Text(z, "name") ?? "";
                    if (name.Length == 0 || TownNamed(Text(z, "town")) is not { } town) { problem($"a conflict zone needs a name and a town of events.json ({name})"); continue; }
                    var (dx, dy) = Step(Text(z, "toward") ?? "north", Math.Clamp(Number(z, "distance", 400), 0, 20000));
                    var (cell, x, y) = OutdoorGrid.Offset(town.Cell, town.X, town.Y, dx, dy);
                    rules.ConflictZones.Add(new Zone(name, cell, x, y, Math.Clamp(Number(z, "metres", 150), 20, 2000), z.TryGetProperty("contested", out var c) && c.ValueKind == JsonValueKind.True, town.Z));
                }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or FormatException)
        {
            problem($"content/pvp.json cannot be read ({ex.Message}); duels only");
            return new PvpRules();
        }
        return rules;

        Kind Unknown(string other) { problem($"unknown rule '{other}' (duels, kingdoms, free or full): duels only"); return Kind.Duels; }
    }

    public Zone? SafeAt(uint cell, float x, float y) => SafeZones.FirstOrDefault(z => Inside(z, cell, x, y));
    public Zone? ConflictAt(uint cell, float x, float y) => ConflictZones.FirstOrDefault(z => Inside(z, cell, x, y));

    private static bool Inside(Zone zone, uint cell, float x, float y) =>
        OutdoorGrid.IsOutdoor(cell) && NpcLifeContent.Apart(cell, x, y, zone.Cell, zone.X, zone.Y) <= zone.Metres;

    /// <summary>
    /// Null when the attacker may attack the defender where they stand (outside a duel), else why not. Each side is a
    /// (name, kingdom, cell, x, y).
    /// </summary>
    public string? WhyNot((string Name, string Kingdom, uint Cell, float X, float Y) attacker,
        (string Name, string Kingdom, uint Cell, float X, float Y) defender, string? authoredSafe = null,
        bool authoredAttackerConflict = false, bool authoredDefenderConflict = false)
    {
        var safe = authoredSafe ?? (SafeAt(attacker.Cell, attacker.X, attacker.Y) ?? SafeAt(defender.Cell, defender.X, defender.Y))?.Name;
        if (safe is not null) return $"{safe} is a safe zone: players fight here only in agreed duels (@duel NAME).";
        if (Rule == Kind.Duels) return "Kingsland is peaceful between players except in duels: @duel NAME challenges someone.";
        if (Rule == Kind.Full) return null;
        if (!authoredAttackerConflict && ConflictAt(attacker.Cell, attacker.X, attacker.Y) is null ||
            !authoredDefenderConflict && ConflictAt(defender.Cell, defender.X, defender.Y) is null)
            return $"Players fight only inside a conflict zone ({string.Join(", ", ConflictZones.Select(z => z.Name))}); elsewhere, duels (@duel NAME).";
        if (Rule == Kind.Free) return null;
        if (attacker.Kingdom.Length == 0) return "In a conflict zone, those pledged to a kingdom fight each other; pledge first (@kingdom).";
        if (defender.Kingdom.Length == 0) return $"{defender.Name} is pledged to no kingdom: only kingdoms fight here.";
        if (attacker.Kingdom.Equals(defender.Kingdom, StringComparison.OrdinalIgnoreCase)) return $"{defender.Name} is of your own kingdom, the {defender.Kingdom}.";
        return null;
    }

    /// <summary>"north", "south-east" and so on, as metres east (x) and north (y).</summary>
    internal static (float Dx, float Dy) Step(string toward, float metres)
    {
        var diagonal = metres / MathF.Sqrt(2);
        return toward.Trim().ToLowerInvariant().Replace(" ", "-") switch
        {
            "north" => (0, metres), "south" => (0, -metres), "east" => (metres, 0), "west" => (-metres, 0),
            "north-east" or "northeast" => (diagonal, diagonal), "north-west" or "northwest" => (-diagonal, diagonal),
            "south-east" or "southeast" => (diagonal, -diagonal), "south-west" or "southwest" => (-diagonal, -diagonal),
            _ => (0, metres)
        };
    }

    private static string? Text(JsonElement row, string key) => row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static float Number(JsonElement row, string key, float fallback) =>
        row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f) ? f
        : row.TryGetProperty(key, out var s) && s.ValueKind == JsonValueKind.String && float.TryParse(s.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var g) ? g
        : fallback;
}
