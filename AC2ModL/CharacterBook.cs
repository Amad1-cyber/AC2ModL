using System.IO;
using System.Text.Json;

namespace AC2ModL;

/// <summary>
/// The characters saved in the Legions world on this PC (characters.json in its world folder), read without touching them: the world
/// rewrites that file as people play, so it is opened for sharing and a half-written file simply reads as "none yet".
/// </summary>
internal sealed record SavedCharacter(string Name, string Account, uint Species, uint Sex, uint Class, int Level, long Gold, long Experience)
{
    // AC2RE's SpeciesType, SexType and ClassType (the dat's own constants), as the world saves them.
    private static string SpeciesName(uint s) => s switch { 1 => "Human", 2 => "Lugian", 4 => "Tumerok", 8 => "Drudge", 16 => "Empyrean", _ => "Unknown" };
    private static string SexName(uint s) => s switch { 0x1000 => "Male", 0x2000 => "Female", _ => "" };
    private static string ClassName(uint c) => c switch { 1 => "Warrior", 2 => "Archer", 4 => "Shaman", 8 => "Exarch", 16 => "Fanatic", _ => "" };

    /// <summary>The title the game's character list gives: "Drudge Male Fanatic".</summary>
    public string Title => string.Join(' ', new[] { SpeciesName(Species), SexName(Sex), ClassName(Class) }.Where(w => w.Length > 0));
}

internal static class CharacterBook
{
    /// <summary>All characters of the local world, ordered by account then name; empty when the world has none or is not installed.</summary>
    public static List<SavedCharacter> Load()
    {
        var path = Path.Combine(LocalWorld.WorldFolder, "characters.json");
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var list = new List<SavedCharacter>();
            foreach (var c in document.RootElement.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                var name = Text(c, "Name");
                if (name.Length == 0) continue;
                list.Add(new SavedCharacter(name, Text(c, "Account"), (uint)Number(c, "Species"), (uint)Number(c, "Sex"), (uint)Number(c, "Class"),
                    (int)Math.Max(1, Number(c, "Level")), (long)Number(c, "Gold"), (long)Number(c, "Experience")));
            }
            return list.OrderBy(c => c.Account, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    private static string Text(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static double Number(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;
}
