using System.IO;
using System.Text.Json;

namespace AC2ModL;

internal sealed record RestoreSubject(int Id, string Title, int Percent);

/// <summary>How far the Legions restoration has come: the comment, the five subjects each 0 to 100%, and the total.</summary>
internal sealed record RestorationInfo(string Comment, int Total, IReadOnlyList<RestoreSubject> Subjects, string Updated);

/// <summary>
/// The restoration list the site keeps at www.mod-ac2.net/legions/restoration.json (the page draws it too). Every item in it is 0, 50 or 100;
/// a subject is the average of its items and the total is the average of the subjects, worked out here exactly as the page does, so the launcher
/// and the page always agree. The last list read is kept in %APPDATA%\AC2ModL so the numbers still show when the site cannot be reached.
/// </summary>
internal static class Restoration
{
    public const string Url = "https://www.mod-ac2.net/legions/restoration.json";

    /// <summary>The site's page, at the part that draws the list (the launcher's restoration link opens it).</summary>
    public const string Page = "https://www.mod-ac2.net/legions/#restoration";

    private static string CachePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AC2ModL", "restoration.json");

    /// <summary>The newest list from the site (kept for next time), else the last one kept, else null.</summary>
    public static async Task<RestorationInfo?> LoadAsync(CancellationToken cancel = default)
    {
        var text = await Downloader.GetTextAsync(Url, cancel);
        if (text is not null && Parse(text) is { } fresh)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!); File.WriteAllText(CachePath, text); } catch (IOException) { }
            return fresh;
        }
        try { return File.Exists(CachePath) ? Parse(File.ReadAllText(CachePath)) : null; }
        catch (IOException) { return null; }
    }

    public static RestorationInfo? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var subjects = new List<RestoreSubject>();
            foreach (var s in root.GetProperty("expectations").EnumerateArray())
            {
                var scores = s.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("score").GetDouble()).ToList();
                var percent = Round(scores.Count == 0 ? 0 : scores.Average());
                subjects.Add(new RestoreSubject(s.TryGetProperty("id", out var id) && id.TryGetInt32(out var n) ? n : subjects.Count + 1,
                                                s.GetProperty("title").GetString() ?? "", percent));
            }
            if (subjects.Count == 0) return null;
            var comment = root.TryGetProperty("comment", out var c) ? c.GetString() ?? "" : "";
            var updated = root.TryGetProperty("updated", out var u) ? u.GetString() ?? "" : "";
            return new RestorationInfo(comment, Round(subjects.Average(x => x.Percent)), subjects, updated);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>Rounds half up, as the page's Math.round does.</summary>
    private static int Round(double value) => (int)Math.Floor(value + 0.5);

    /// <summary>The comment's first sentence, for the small space in the window.</summary>
    public static string FirstSentence(string comment)
    {
        var end = comment.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 ? comment[..(end + 1)] : comment;
    }
}
