using System.Globalization;
using System.Text.Json;

namespace MODAC2.Server;

/// <summary>
/// A world's own rules (2026-12-10, your "players can make their own servers with their own rules"): <c>rules.json</c> beside the
/// world's characters.json, written by the Legions Server Tool and read once when the world, or its bridge, starts. A world without
/// the file keeps the engine's own rules and its command line, so AC2ModL's worlds are unchanged. Every value is kept within the
/// range the game can carry, and the log says what was applied.
/// </summary>
internal sealed class ServerRules
{
    public const string FileName = "rules.json";
    public const string Nobody = "nobody", AdminsOnly = "admins", Everyone = "everyone";
    public const string OpenAccounts = "open", HostAccounts = "host";

    /// <summary>The highest level a character can reach: 1 to the level table's last (150). The engine's own is 50.</summary>
    public uint MaxLevel { get; set; } = PlayerProgression.DefaultMaximumLevel;
    /// <summary>Multiplies the experience characters earn (0.1 to 10).</summary>
    public double ExperienceRate { get; set; } = 1;
    /// <summary>Multiplies the craft experience crafting and gathering teach (0.1 to 10).</summary>
    public double CraftExperienceRate { get; set; } = 1;
    /// <summary>A character below this level is raised to it when it enters the world (1 to <see cref="MaxLevel"/>).</summary>
    public uint StartLevel { get; set; } = 1;
    /// <summary>Pyreal gold a new character starts with; 0 keeps the game's own 35 to 75.</summary>
    public uint StartGold { get; set; }
    /// <summary>Most accounts signed in through the bridge at once; 0: no limit of the world's own.</summary>
    public int MaxPlayers { get; set; }
    /// <summary>Most characters an account may have, 1 to 5 (the game's character screen holds five); 0: five.</summary>
    public int MaxCharactersPerAccount { get; set; }
    /// <summary>Who makes accounts: <c>open</c> (players register with a PIN code) or <c>host</c> (only the host adds them).</summary>
    public string NewAccounts { get; set; } = OpenAccounts;
    /// <summary>Who may use the test commands (@xp, @gold, @item, @goto...): <c>nobody</c>, <c>admins</c> (the world's admin accounts) or <c>everyone</c>.</summary>
    public string GameMasterCommands { get; set; } = Nobody;

    /// <summary>The rules in force (the engine's own until <see cref="Load"/> reads a file).</summary>
    public static ServerRules Current { get; private set; } = new();
    /// <summary>Whether a rules.json was read: only then do the rules decide the test commands instead of <c>--dev</c>.</summary>
    public static bool Loaded { get; private set; }

    public bool RegistrationOpen => !string.Equals(NewAccounts, HostAccounts, StringComparison.OrdinalIgnoreCase);
    /// <summary>Whether the world runs with the test commands on at all (for everyone, or for its admins only: <see cref="AdminsOnlyCommands"/>).</summary>
    public bool DevWorld => GameMasterCommands is Everyone or AdminsOnly;
    public bool AdminsOnlyCommands => GameMasterCommands == AdminsOnly;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    /// <summary>The rules file of the world whose characters are at <paramref name="dataPath"/>.</summary>
    public static string PathFor(string dataPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataPath)) ?? AppContext.BaseDirectory, FileName);

    /// <summary>Reads the world's rules.json, if it has one, and puts its rules in force. A file that cannot be read leaves the engine's own rules (and says so).</summary>
    public static void Load(string dataPath)
    {
        var path = PathFor(dataPath);
        if (!File.Exists(path)) return;
        try
        {
            var rules = Parse(File.ReadAllText(path));
            Apply(rules);
            Log.Info($"Rules from {path}: {rules.Describe()}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"Could not read {path}: {ex.Message} The engine's own rules stand.");
        }
    }

    /// <summary>The rules in a rules.json text, each value brought within its range (an unknown word is the safe choice).</summary>
    public static ServerRules Parse(string json)
    {
        var rules = JsonSerializer.Deserialize<ServerRules>(json, Json) ?? new ServerRules();
        rules.MaxLevel = Math.Clamp(rules.MaxLevel, 1u, PlayerProgression.LevelCount);
        rules.ExperienceRate = Rate(rules.ExperienceRate);
        rules.CraftExperienceRate = Rate(rules.CraftExperienceRate);
        rules.StartLevel = Math.Clamp(rules.StartLevel, 1u, rules.MaxLevel);
        rules.StartGold = Math.Min(rules.StartGold, 10_000_000u);
        rules.MaxPlayers = Math.Clamp(rules.MaxPlayers, 0, 500);
        rules.MaxCharactersPerAccount = Math.Clamp(rules.MaxCharactersPerAccount, 0, CharacterStore.DefaultPerAccount);
        rules.NewAccounts = string.Equals(rules.NewAccounts?.Trim(), HostAccounts, StringComparison.OrdinalIgnoreCase) ? HostAccounts : OpenAccounts;
        rules.GameMasterCommands = (rules.GameMasterCommands ?? "").Trim().ToLowerInvariant() switch
        {
            Everyone => Everyone,
            AdminsOnly or "admin" => AdminsOnly,
            _ => Nobody,
        };
        return rules;
    }

    /// <summary>A rate within 0.1 to 10 (not a number: 1).</summary>
    private static double Rate(double value) => double.IsFinite(value) ? Math.Clamp(Math.Round(value, 2), 0.1, 10) : 1;

    public static void Apply(ServerRules rules)
    {
        Current = rules;
        Loaded = true;
        PlayerProgression.MaximumLevel = rules.MaxLevel;
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Character experience as this world gives it (at least 1 when there was any).</summary>
    public uint ScaleExperience(uint amount) =>
        amount == 0 || ExperienceRate == 1 ? amount : (uint)Math.Clamp(Math.Round(amount * ExperienceRate), 1, uint.MaxValue);

    /// <summary>Craft experience as this world teaches it (at least 1 when there was any).</summary>
    public ulong ScaleCraftExperience(ulong amount) =>
        amount == 0 || CraftExperienceRate == 1 ? amount : (ulong)Math.Clamp(Math.Round(amount * CraftExperienceRate), 1, ulong.MaxValue / 2);

    public string Describe()
    {
        static string Times(double rate) => rate.ToString("0.##", CultureInfo.InvariantCulture) + "x";
        return $"max level {MaxLevel}, experience {Times(ExperienceRate)}, craft experience {Times(CraftExperienceRate)}, " +
               $"start level {StartLevel}, start gold {(StartGold > 0 ? StartGold.ToString(CultureInfo.InvariantCulture) : "the game's 35 to 75")}, " +
               $"players online {(MaxPlayers > 0 ? "up to " + MaxPlayers : "no limit of its own")}, " +
               $"characters per account {(MaxCharactersPerAccount > 0 ? MaxCharactersPerAccount : CharacterStore.DefaultPerAccount)}, " +
               $"new accounts {(RegistrationOpen ? "players register" : "the host adds them")}, test commands {GameMasterCommands}";
    }
}
