// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>Profession ownership comes from the installed Hum/Lug/Tum script classes, including passive adepts whose species field is zero.</summary>
internal static class ProfessionRules
{
    public static uint Species(string script) => script.Split('_')[0] switch { "Hum" => 1, "Lug" => 2, "Tum" => 4, _ => 0 };

    public static string Family(string script)
    {
        var words = script.Split('_');
        return words.Length >= 4 && Species(script) != 0 && words[1] is "Ma" or "Me" or "Mi" ? words[2] : "";
    }

    public static string? Refusal(uint species, IEnumerable<SkillDefinition> trained, SkillDefinition candidate)
    {
        if (candidate.NativeSpecies != 0 && candidate.NativeSpecies != species) return "Your species cannot learn this skill.";
        if (candidate.Profession.Length == 0) return null;
        // Regardless of case (build 174): the 2002 scripts spell the Tumerok Hivekeeper's adept "Hivekeeper" and its twenty skills
        // "HiveKeeper", and an exact comparison told a Hivekeeper Adept they already followed another profession.
        var other = trained.FirstOrDefault(s => s.Profession.Length > 0 && !string.Equals(s.Profession, candidate.Profession, StringComparison.OrdinalIgnoreCase));
        return other is null ? null : $"You already follow {other.Profession}; untrain its profession skills before choosing {candidate.Profession}.";
    }
}
