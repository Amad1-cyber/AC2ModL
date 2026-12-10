// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// TEMPORARY diagnostics for the Legions inventory work: MODAC2_EXP is a comma list of switches that change what the world sends the game, so a
/// variant can be tried on a scratch world without rebuilding. Nothing is read when the variable is not set; to be removed with the work.
/// </summary>
internal static class Experiment
{
    private static readonly HashSet<string> Switches =
        (Environment.GetEnvironmentVariable("MODAC2_EXP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool Has(string name) => Switches.Contains(name);
    public static string Describe() => Switches.Count == 0 ? "" : string.Join(",", Switches);
}
