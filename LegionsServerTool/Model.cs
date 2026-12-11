using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LegionsServerTool;

/// <summary>Who can join a world.</summary>
public enum Reach
{
    /// <summary>Only this PC (the bridge on 127.0.0.1).</summary>
    ThisPc,
    /// <summary>This PC and the home network: the players' port for private addresses, found by a broadcast too.</summary>
    Lan,
    /// <summary>The internet by IP address: the players' port forwarded on the router, or a rented server's public address.</summary>
    Internet,
    /// <summary>The internet through a Cloudflare tunnel: no port to forward.</summary>
    Cloudflare,
}

/// <summary>One world the tool hosts: where it is, its data, its join code, its ports and how players reach it. Its rules live in the world's own rules.json.</summary>
public sealed class ServerProfile
{
    public string Name { get; set; } = "My Legions world";
    /// <summary>The world folder: characters.json, rules.json, world-craft.json, accounts.json, admins.json, the logs.</summary>
    public string Folder { get; set; } = "";
    /// <summary>The Legions world data (portal.dat, cell_1.dat, local_English.dat...).</summary>
    public string Dats { get; set; } = "";
    /// <summary>The join code (the bridge's token): players give it with the address. 16 to 64 letters, digits, - or _.</summary>
    public string Code { get; set; } = "";
    /// <summary>The world's two UDP ports (this one and the next), on 127.0.0.1 only.</summary>
    public int WorldPort { get; set; } = 9500;
    /// <summary>The bridge's own port on 127.0.0.1 (TCP): this PC joins there, and a Cloudflare tunnel delivers there.</summary>
    public int BridgePort { get; set; } = 9590;
    /// <summary>The players' port (TCP): players on the network, or the internet, join there.</summary>
    public int PlayersPort { get; set; } = 9450;
    public Reach Reach { get; set; } = Reach.Lan;
    /// <summary>The tool runs on a rented server (a VPS): the guidance says so.</summary>
    public bool RentedServer { get; set; }
    /// <summary>This PC's address on its network, the one the router forwards to (LAN and Internet).</summary>
    public string LanAddress { get; set; } = "";
    /// <summary>The address players on the internet use: the public IPv4 address, or a name that points at it (Internet).</summary>
    public string PublicAddress { get; set; } = "";
    /// <summary>Cloudflare: a quick tunnel (no account; a new address each start) or the host's own named tunnel.</summary>
    public bool QuickTunnel { get; set; } = true;
    /// <summary>The named tunnel's public hostname (play.example.com).</summary>
    public string TunnelHostname { get; set; } = "";
    /// <summary>The named tunnel's connector token, sealed for this Windows user (Dpapi); never kept in plain text.</summary>
    public string SealedTunnelToken { get; set; } = "";
    /// <summary>The World Craft 3 world last put into this world (its name in AC2Worlds, or the file it came from); "" for the Legions world as it comes.</summary>
    public string WorldCraftSource { get; set; } = "";

    [JsonIgnore] public string CharactersFile => Path.Combine(Folder, "characters.json");
    [JsonIgnore] public string RulesFile => Path.Combine(Folder, "rules.json");
    [JsonIgnore] public string WorldCraftFile => Path.Combine(Folder, "world-craft.json");
    [JsonIgnore] public string LogFolder => Path.Combine(Folder, "logs");

    public static string NewCode() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static bool IsValidCode(string? code) =>
        code is { Length: >= 16 and <= 64 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // Not written to worlds.json: only its sealed form is (it was written there in plain text before build 2).
    [JsonIgnore]
    public string? TunnelToken
    {
        get
        {
            if (SealedTunnelToken.Length == 0) return null;
            try { return Encoding.UTF8.GetString(AC2ModL.Dpapi.Unprotect(Convert.FromBase64String(SealedTunnelToken), Encoding.UTF8.GetBytes("legions-tunnel"))); }
            catch (Exception) { return null; }
        }
        set => SealedTunnelToken = string.IsNullOrEmpty(value) ? ""
            : Convert.ToBase64String(AC2ModL.Dpapi.Protect(Encoding.UTF8.GetBytes(value.Trim()), Encoding.UTF8.GetBytes("legions-tunnel")));
    }
}

/// <summary>The worlds the tool knows, kept in %LOCALAPPDATA%\Legions Server Tool\worlds.json.</summary>
public static class ProfileStore
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Legions Server Tool");
    public static string WorldsRoot => Path.Combine(Root, "Worlds");
    private static string FilePath => Path.Combine(Root, "worlds.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static List<ServerProfile> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<ServerProfile>>(File.ReadAllText(FilePath), Json) ?? [] : []; }
        catch (Exception) { return []; }
    }

    public static void Save(IEnumerable<ServerProfile> profiles)
    {
        Directory.CreateDirectory(Root);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(profiles.ToList(), Json));
        File.Move(temporary, FilePath, overwrite: true);
    }

    /// <summary>A folder name made from a world's name (letters, digits, space, - and _), not yet taken.</summary>
    public static string NewFolder(string name)
    {
        var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Trim();
        if (safe.Length == 0) safe = "Legions world";
        var folder = Path.Combine(WorldsRoot, safe);
        for (var n = 2; Directory.Exists(folder); n++) folder = Path.Combine(WorldsRoot, $"{safe} {n}");
        return folder;
    }
}

/// <summary>
/// A world's own rules: the world's rules.json, which the Legions engine (1.0.9.232 and later) reads when the world and its bridge
/// start. Every value is kept within what the engine allows (it clamps them again itself).
/// </summary>
public sealed class WorldRules
{
    public uint MaxLevel { get; set; } = 50;
    public double ExperienceRate { get; set; } = 1;
    public double CraftExperienceRate { get; set; } = 1;
    public uint StartLevel { get; set; } = 1;
    public uint StartGold { get; set; }
    public int MaxPlayers { get; set; }
    public int MaxCharactersPerAccount { get; set; }
    /// <summary>"open": players register with a PIN code; "host": only the host adds accounts.</summary>
    public string NewAccounts { get; set; } = "open";
    /// <summary>"nobody", "admins" or "everyone": who may use the test commands (@xp, @gold, @item, @goto...).</summary>
    public string GameMasterCommands { get; set; } = "nobody";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    public static WorldRules Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<WorldRules>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Checks and fits each value; null when all is well, else what to correct.</summary>
    public string? Problem()
    {
        if (MaxLevel is < 1 or > 150) return "Max level is 1 to 150 (the game's own is 50).";
        if (ExperienceRate is < 0.1 or > 10 || CraftExperienceRate is < 0.1 or > 10) return "The experience rates are 0.1 to 10 (1 is the game's own).";
        if (StartLevel < 1 || StartLevel > MaxLevel) return $"The start level is 1 to the max level ({MaxLevel}).";
        if (StartGold > 10_000_000) return "The start gold is at most 10,000,000.";
        if (MaxPlayers is < 0 or > 500) return "Most players online is 0 (no limit) to 500.";
        if (MaxCharactersPerAccount is < 0 or > 5) return "Characters per account is 1 to 5 (the game's screen holds five).";
        return null;
    }
}

/// <summary>A world's accounts as its files keep them: accounts.json (names with a PIN code) and admins.json (the host's admin accounts).</summary>
public static class WorldAccounts
{
    public sealed record Account(string Name, bool HasPin, bool Admin);

    public static List<Account> List(string folder)
    {
        var admins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var adminFile = Path.Combine(folder, "admins.json");
            if (File.Exists(adminFile)) foreach (var name in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(adminFile)) ?? []) admins.Add(name);
        }
        catch (Exception) { }
        var list = new List<Account>();
        try
        {
            var file = Path.Combine(folder, "accounts.json");
            if (File.Exists(file))
                using (var document = JsonDocument.Parse(File.ReadAllText(file)))
                    foreach (var entry in document.RootElement.EnumerateObject())
                    {
                        var name = entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                            ? n.GetString() ?? entry.Name : entry.Name;
                        var hasPin = entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("StoredKey", out var key) &&
                                     key.ValueKind == JsonValueKind.String && key.GetString()!.Length > 0;
                        list.Add(new Account(name, hasPin, admins.Contains(name)));
                    }
        }
        catch (Exception) { }
        foreach (var admin in admins.Where(a => !list.Any(x => x.Name.Equals(a, StringComparison.OrdinalIgnoreCase))))
            list.Add(new Account(admin, false, true));
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
