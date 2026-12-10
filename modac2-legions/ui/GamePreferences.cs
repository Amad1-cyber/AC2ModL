using System.Text.RegularExpressions;

namespace MODAC2.UI;

/// <summary>
/// Remastery Grade 4's nature distances (your "grass from afar must be sighted also, all nature aspects like flowers also must be
/// visible and not disabled until reached"). The 2002 game keeps its options in Documents\Microsoft\Asheron's Call 2\
/// Preferences.ini, and its grass and flowers, the "landscape frills", were set to Low there: drawn only round the player. When
/// the game is started from a Remastery Grade 4 copy, the grass and flowers, the scenery (trees, rocks) and the landscape are set
/// to the game's highest distance first. Only those three lines are touched, only ever raised, and the file as it was is kept
/// once beside it (Preferences.ini.before-remastery). A game that has never run has no file yet: it makes one, and the next
/// start raises it.
/// </summary>
internal static class GamePreferences
{
    internal const int NatureGrade = 4;

    /// <summary>
    /// Remastery Grade 6's filtering and light: the game's own Anisotropic Filtering checkbox ("greatly increases the quality of textured
    /// surfaces", sharp ground and walls at a slant) and its Cloud Shadows checkbox ("animating cloud shadows on the landscape"), both
    /// 0 in the 2002 defaults. Raised to 1 on a Grade 6 copy at Play, never lowered (a player who turned one off in the game's own
    /// options keeps it off only until the next start of a Grade 6 copy, like the nature distances).
    /// </summary>
    internal const int FilteringGrade = 6;
    internal static readonly string[] FilteringKeys = ["AnisotropicFiltering", "LandscapeCloudShadows"];
    private static readonly string[] Levels = ["Low", "Medium", "High"];
    internal static readonly string[] NatureKeys = ["LandscapeFrillDistance", "SceneryDrawDistance", "LandscapeDrawDistance"];

    /// <summary>From Grade 10 on the landscape is drawn at the Options window's Very High (above High), kept by the game as a valid choice.</summary>
    internal const int FullLandscapeGrade = 10;
    internal const string FullLandscape = "VeryHigh";

    /// <summary>
    /// The game's Configuration window (2 December 2026, your "fix the loading point of the game and let it successfully load all of the game
    /// faster, no stopping moment"). With <c>RunConfigTool=1</c> in Preferences.ini the 2002 client starts ac2config.exe first and waits for
    /// someone to press OK, and the window's answer writes the file back with 1: every start stopped there. Before the game starts the line is
    /// set to 0 (the options stay in the game's own Options window). The file as it was is kept once beside it (.before-no-configuration).
    /// Returns whether the line was changed.
    /// </summary>
    internal static bool SkipConfigurationWindow(string? file = null)
    {
        file ??= FilePath;
        try
        {
            if (!File.Exists(file)) return false;
            var text = File.ReadAllText(file);
            var updated = Regex.Replace(text, @"(?m)^RunConfigTool=1(
?)$", "RunConfigTool=0$1");
            if (updated == text) return false;
            var backup = file + ".before-no-configuration";
            if (!File.Exists(backup)) File.Copy(file, backup);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, updated);
            File.Move(temporary, file, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The 2002 game's own options file.</summary>
    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "Microsoft", "Asheron's Call 2", "Preferences.ini");

    /// <summary>
    /// The grade chosen for a Remastery copy in the Player (4 December 2026, your "add disable remastery and enable remastery grade 1 to 10"),
    /// kept in the copy as remastery-choice.json: 0 is Remastery off (the Player then starts the installed 2002 game), 1 to 10 a grade.
    /// Null when nothing was chosen: the copy is played at the grade it was made to.
    /// </summary>
    internal const string ChoiceFile = "remastery-choice.json";

    internal static int? ChosenGrade(string gameFolder)
    {
        try
        {
            var path = Path.Combine(gameFolder, ChoiceFile);
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            return document.RootElement.TryGetProperty("grade", out var grade) && grade.TryGetInt32(out var value) && value is >= 0 and <= 10 ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    internal static void Choose(string gameFolder, int grade)
    {
        if (grade is < 0 or > 10) throw new ArgumentOutOfRangeException(nameof(grade));
        var path = Path.Combine(gameFolder, ChoiceFile);
        File.WriteAllText(path + ".tmp", $"{{ \"grade\": {grade} }}");
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>The grade a copy is played at: the chosen one, never above the grade the copy was made to (the installed game: 0).</summary>
    internal static int PlayedGrade(string gameFolder) =>
        RemasteryGrade(gameFolder) is var made && ChosenGrade(gameFolder) is { } chosen ? Math.Min(chosen, made) : RemasteryGrade(gameFolder);

    /// <summary>The Remastery grade of a game folder (its remaster-grade1.json manifest), 0 for the installed original.</summary>
    internal static int RemasteryGrade(string gameFolder)
    {
        try
        {
            var manifest = Path.Combine(gameFolder, "remaster-grade1.json");
            if (!File.Exists(manifest)) return 0;
            using var stream = File.OpenRead(manifest);
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            return document.RootElement.TryGetProperty("grade", out var grade) && grade.TryGetInt32(out var value) ? value : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return 0; }
    }

    /// <summary>
    /// Before the game starts from <paramref name="gameFolder"/>: on a Grade 4 copy, the nature distances raised to High, on a Grade 6
    /// copy the anisotropic filtering and cloud shadows switched on besides. Returns what was raised ("LandscapeFrillDistance Low to
    /// High"), empty when nothing changed or the file is not there yet.
    /// </summary>
    internal static List<string> RaiseNatureDistances(string gameFolder, string? file = null)
    {
        var raised = new List<string>();
        var grade = PlayedGrade(gameFolder); // the grade chosen in the Player (remastery-choice.json), at most the copy's own
        if (grade < NatureGrade) return raised;
        file ??= FilePath;
        try
        {
            if (!File.Exists(file)) return raised;
            var text = File.ReadAllText(file);
            var updated = Raise(text, raised, grade);
            if (raised.Count == 0) return raised;
            var backup = file + ".before-remastery";
            if (!File.Exists(backup)) File.Copy(file, backup);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, updated);
            File.Move(temporary, file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { raised.Clear(); }
        return raised;
    }

    /// <summary>
    /// How many sounds the game plays at once. Its own default, 32, is easily filled now that the land is full of creatures (11,600
    /// since 0.4.58), and the ambience (the land's and rooms' own sounds) is then the first to fall silent (your "restore ambience
    /// SFX everywhere"): raised to 64 on a Grade 4 copy, never lowered.
    /// </summary>
    internal const int SoundVoices = 64;

    /// <summary>The options text with the three nature distances at High (each raised in place, or added to [Graphics]) and the
    /// game's sound voices at <see cref="SoundVoices"/>; from <paramref name="grade"/> 6 on, the anisotropic filtering and the cloud
    /// shadows on as well.</summary>
    internal static string Raise(string text, List<string> raised, int grade = NatureGrade)
    {
        var voices = new Regex(@"(?m)^NumPlayingSounds=([0-9.]+)");
        if (voices.Match(text) is { Success: true } set && double.TryParse(set.Groups[1].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var count) && count < SoundVoices)
        {
            text = voices.Replace(text, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"NumPlayingSounds={SoundVoices:0.000000}"), 1);
            raised.Add($"NumPlayingSounds {count:0} to {SoundVoices}");
        }
        foreach (var key in NatureKeys)
        {
            // The value runs to the end of its line (the file has Windows line ends: "$" alone would not match before "\r").
            var line = new Regex($@"(?m)^{key}=([^\r\n]*)");
            var match = line.Match(text);
            if (match.Success)
            {
                var now = Array.IndexOf(Levels, match.Groups[1].Value.Trim());
                if (now >= 0 && now < Levels.Length - 1)
                {
                    text = line.Replace(text, $"{key}={Levels[^1]}", 1);
                    raised.Add($"{key} {Levels[now]} to {Levels[^1]}");
                }
            }
            else if (Regex.Match(text, @"(?m)^\[Graphics\][^\r\n]*\r?\n") is { Success: true } section)
            {
                text = text.Insert(section.Index + section.Length, $"{key}={Levels[^1]}" + (section.Value.EndsWith("\r\n") ? "\r\n" : "\n"));
                raised.Add($"{key} set to {Levels[^1]}");
            }
        }
        // Grade 10 (4 December 2026, your "adjust draw distance to full"): the landscape at Very High, the fifth choice the game's own Options
        // window has above High (the program turns it into a view radius of 8 instead of High's 6, ac2client.exe 0x51B6D1); the scenery's and
        // the grass's top choice is High already (the grass itself reaches farther in the copy's program: Remaster's FrillDistance).
        if (grade >= FullLandscapeGrade && new Regex(@"(?m)^LandscapeDrawDistance=([^\r\n]*)") is var landscape &&
            landscape.Match(text) is { Success: true } current && current.Groups[1].Value.Trim() != FullLandscape)
        {
            raised.Add($"LandscapeDrawDistance {current.Groups[1].Value.Trim()} to {FullLandscape}");
            text = landscape.Replace(text, $"LandscapeDrawDistance={FullLandscape}", 1);
        }
        if (grade >= FilteringGrade)
            foreach (var key in FilteringKeys)
            {
                var line = new Regex($@"(?m)^{key}=([^\r\n]*)");
                var match = line.Match(text);
                if (match.Success)
                {
                    if (match.Groups[1].Value.Trim() != "0") continue; // already on (or a value this code does not know: left alone)
                    text = line.Replace(text, $"{key}=1", 1);
                    raised.Add($"{key} off to on");
                }
                else if (Regex.Match(text, @"(?m)^\[Graphics\][^\r\n]*\r?\n") is { Success: true } section)
                {
                    text = text.Insert(section.Index + section.Length, $"{key}=1" + (section.Value.EndsWith("\r\n") ? "\r\n" : "\n"));
                    raised.Add($"{key} set on");
                }
            }
        return text;
    }
}
