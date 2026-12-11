using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace WorldCraft3;

/// <summary>
/// A link in World Craft 3 to the live Legions world: the Legions side world of www.mod-ac2.net (live player count from /legions/status, a
/// browser link to https://www.mod-ac2.net/legions/), and whether the world on this PC is running right now. It replaces World Craft 1's
/// Kingsland card.
/// </summary>
internal static class LegionsLink
{
    public const string WorldName = "Legions";
    public const string Host = "www.mod-ac2.net";
    public const string SiteUrl = "https://www.mod-ac2.net/legions/";
    public const string StatusUrl = "https://www.mod-ac2.net/legions/status";

    public static void OpenSite()
    {
        try { Process.Start(new ProcessStartInfo(SiteUrl) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }

    public sealed record Status(bool Online, int? Players);

    /// <summary>Reads the site's answer ({"world":"Legions","online":true,"players":3}); null when it is not one.</summary>
    public static Status? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("online", out var online) || online.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            int? players = root.TryGetProperty("players", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n) && n is >= 0 and < 10000 ? n : null;
            return new Status(online.GetBoolean(), players);
        }
        catch (JsonException) { return null; }
    }

    public static string Describe(Status? status) => status switch
    {
        null => "Status unavailable",
        { Online: false } => "Offline right now",
        { Players: 0 } => "Online · nobody in the world yet",
        { Players: 1 } => "Online · 1 player",
        { Players: { } n } => $"Online · {n} players",
        _ => "Online"
    };

    public static async Task<string> FetchStatusTextAsync(CancellationToken cancel)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 16 * 1024 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            using var request = new HttpRequestMessage(HttpMethod.Get, StatusUrl);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var response = await http.SendAsync(request, cancel);
            return Describe(response.IsSuccessStatusCode ? Parse(await response.Content.ReadAsStringAsync(cancel)) : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException) { return Describe(null); }
    }

    /// <summary>Whether the Legions world on this PC has written its player list in the last few seconds (a running server does, every second or so).</summary>
    public static bool LocalWorldRunning() =>
        File.Exists(Path.Combine(CraftWorld.LegionsWorldFolder, "editor-runtime", "players.json")) &&
        DateTime.UtcNow - File.GetLastWriteTimeUtc(Path.Combine(CraftWorld.LegionsWorldFolder, "editor-runtime", "players.json")) < TimeSpan.FromSeconds(8);

    public static Button ToolbarButton() =>
        Theme.Button($"{WorldName} ↗", (_, _) => OpenSite(), $"Open the Legions world's page at {Host} ({SiteUrl})");

    /// <summary>The card: the Legions world's name, its site, its live status, and (when given) a button that opens the Legions world on this PC.</summary>
    public static Border BuildCard(Window? owner, Action<CraftWorld>? openLegions, out Action refreshStatus)
    {
        var statusText = new TextBlock { Text = $"Checking {Host}…", Foreground = Theme.Gold, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        var hyperlink = new Hyperlink(new Run($"{Host}/legions")) { NavigateUri = new Uri(SiteUrl), Foreground = Theme.Gold };
        hyperlink.RequestNavigate += (_, e) => { OpenSite(); e.Handled = true; };
        var hostLine = new TextBlock { Foreground = Theme.Dim, Margin = new Thickness(0, 1, 0, 0) };
        hostLine.Inlines.Add(new Run("Asheron's Call 2: Legions · "));
        hostLine.Inlines.Add(hyperlink);

        var left = new StackPanel();
        left.Children.Add(new TextBlock { Text = WorldName, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.Silver });
        left.Children.Add(hostLine);
        left.Children.Add(statusText);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = openLegions is null ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0) };
        var open = new Button { Content = "Visit site ↗", Background = Theme.Royal, MinWidth = 100 };
        open.Click += (_, _) => OpenSite();
        actions.Children.Add(open);
        if (openLegions is not null)
        {
            var edit = Theme.Button("Edit the Legions world", (_, _) =>
            {
                try
                {
                    if (!CraftWorld.IsLegionsWorldFolder(CraftWorld.LegionsWorldFolder))
                        throw new IOException($"The Legions world is not set up on this PC yet (no characters.json and dats folder in {CraftWorld.LegionsWorldFolder}). Start it once from AC2ModL.");
                    openLegions(CraftWorld.FromLegionsWorld());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                { MessageBox.Show(owner, ex.Message, "World Craft 3"); }
            }, "Open the Legions world the AC2ModL launcher hosts on this PC");
            actions.Children.Add(edit);
        }

        UIElement body;
        if (openLegions is null)
        {
            var stacked = new StackPanel();
            stacked.Children.Add(left); stacked.Children.Add(actions);
            body = stacked;
        }
        else
        {
            var dock = new DockPanel();
            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions); dock.Children.Add(left);
            body = dock;
        }

        refreshStatus = async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var site = await FetchStatusTextAsync(timeout.Token);
                statusText.Text = $"{site}  ·  this PC: {(LocalWorldRunning() ? "world running" : "world not running")}";
            }
            catch (OperationCanceledException) { statusText.Text = "Status unavailable"; }
        };

        return new Border
        {
            Child = body, Background = Theme.Panel, BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 8, 0, 4)
        };
    }
}
