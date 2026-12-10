using System.Text.Json;

namespace MODAC2.Server;

/// <summary>A way of fighting from a distance (content/creature-roles.json).</summary>
internal sealed record CreatureRole(string Kind, string[] Words, float Range, double Armour, string Hit, string Miss, string Skill = "", string Afflicts = "")
{
    /// <summary>A skill whose harmful over-time, stun and modifier effects the spell also puts on the player it hits ("0x59": Flame Bolt's burn); 0 for none (CreatureAfflictions.cs).</summary>
    public uint AfflictsId => uint.TryParse(Afflicts.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var id) ? id : 0;

    /// <summary>The skill whose visual effect the game draws for this role's attack ("0x60": a basic magic bolt); 0 for none.</summary>
    public uint SkillId => uint.TryParse(Skill.Replace("0x", "", StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.HexNumber, null, out var id) ? id : 0;
}

/// <summary>
/// Creatures that fight from a distance (0.4.47, the 1.0.00 list's "ranged and magic creature AI"). The 2002 data does not
/// say which creatures do, so Kingsland chooses by name (content/creature-roles.json): Gurog Sorcerers, Shamans and
/// Warlocks and the Drudge Mystics, for example, cast from up to 18 m instead of walking up to strike. Like any blow,
/// a spell needs a clear line (CreatureAggression.Reachable and SurfacePlacement.OutdoorSight); armour stops half of it.
/// Every other creature fights at arm's length (<see cref="MeleeReach"/>).
/// </summary>
internal static class CreatureRoles
{
    /// <summary>How close a creature without a role comes before it strikes.</summary>
    public const float MeleeReach = 4f;

    private static CreatureRole[] _roles = [];
    private static readonly Dictionary<string, CreatureRole?> _byName = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    public static IReadOnlyList<CreatureRole> Roles => _roles;

    /// <summary>Reads the roles; a file that cannot be read leaves none (every creature fights at arm's length) and says why.</summary>
    public static string Load(string path)
    {
        lock (Gate) { _byName.Clear(); _roles = []; }
        if (!File.Exists(path)) return "Creature roles: none (content/creature-roles.json is missing); every creature fights at arm's length.";
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var roles = json.RootElement.GetProperty("roles").Deserialize<CreatureRole[]>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            var valid = roles.Where(r => r is not null && r.Words is { Length: > 0 } && r.Words.All(w => !string.IsNullOrWhiteSpace(w)) &&
                r.Range is > MeleeReach and <= 40 && r.Armour is >= 0 and <= 1 && !string.IsNullOrWhiteSpace(r.Hit) && !string.IsNullOrWhiteSpace(r.Miss)).ToArray();
            lock (Gate) _roles = valid;
            return $"Creature roles: {string.Join("; ", valid.Select(r => $"{r.Kind} ({string.Join(", ", r.Words)}) from {r.Range:0} m"))}" +
                   (valid.Length < roles.Length ? $"; {roles.Length - valid.Length} left out for invalid rules." : ".");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
        { return $"Creature roles could not be read ({ex.Message}); every creature fights at arm's length."; }
    }

    /// <summary>The creature's role, if its name has one of a role's words.</summary>
    public static CreatureRole? Of(WorldActor creature)
    {
        lock (Gate)
        {
            if (_byName.TryGetValue(creature.Name, out var known)) return known;
            var role = _roles.FirstOrDefault(r => r.Words.Any(w => creature.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            _byName[creature.Name] = role;
            return role;
        }
    }

    /// <summary>How close the creature comes before it attacks.</summary>
    public static float Reach(WorldActor creature) => Of(creature)?.Range ?? MeleeReach;
}
