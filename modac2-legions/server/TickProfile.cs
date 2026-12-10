// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;

namespace MODAC2.Server;

/// <summary>
/// Where a world tick's time goes, part by part (0.4.60, for "fix server load weapon speed"): only with MODAC2_DIAG_TICKS=1,
/// reported with the tick times every 15 seconds. Off, each lap is one comparison.
/// </summary>
internal static class TickProfile
{
    public static readonly bool On = Environment.GetEnvironmentVariable("MODAC2_DIAG_TICKS") == "1";
    private static readonly Dictionary<string, (double Total, double Longest)> Parts = new();
    private static long _mark;

    public static void Start() { if (On) _mark = Stopwatch.GetTimestamp(); }

    public static void Lap(string part)
    {
        if (!On) return;
        var now = Stopwatch.GetTimestamp();
        var ms = (now - _mark) * 1000.0 / Stopwatch.Frequency; _mark = now;
        var (total, longest) = Parts.GetValueOrDefault(part);
        Parts[part] = (total + ms, Math.Max(longest, ms));
    }

    /// <summary>The parts, the costliest first ("creatures 4.1 ms a tick (longest 12)"), then cleared.</summary>
    public static string Take(int ticks)
    {
        var text = string.Join(", ", Parts.OrderByDescending(p => p.Value.Total)
            .Select(p => $"{p.Key} {p.Value.Total / Math.Max(1, ticks):0.00} ms (longest {p.Value.Longest:0.0})"));
        Parts.Clear();
        return text;
    }
}
