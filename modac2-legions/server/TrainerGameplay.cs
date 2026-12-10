namespace MODAC2.Server;

/// <summary>
/// Trainers: the 2002 skills window trains skills by itself, so Kingsland's trainers advise rather than teach. <c>@trainable</c>
/// (anywhere) lists the skills the character could train now, with their cost in skill credits, and the nearest that wait
/// for something (a level, a prerequisite, credits); a teaching stone or a trainer double-clicked says the same. The rules
/// are the skills window's own (<see cref="TrainSkill"/>), from the installed skill records.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>Why a skill cannot be trained now, or null when it can (the same checks as training, without training).</summary>
    private string? CannotTrain(SavedCharacter character, SkillDefinition skill)
    {
        if (character.Skills.ContainsKey(skill.Id)) return "known";
        // The 2002 data's "Monster Skill" is a creatures' template its flags do not mark hidden or untrainable (0.4.67: the real-game
        // check's @train picked it); no player trains it.
        if (skill.NotTrainableByPlayer || skill.Hidden || skill.Name.Equals("Monster Skill", StringComparison.OrdinalIgnoreCase)) return "not trainable";
        if (ProfessionRefusal(character, skill) is { } professionError) return professionError;
        if (character.Level < skill.Level) return $"level {skill.Level}";
        foreach (var (parent, rank) in skill.Required)
            if (!character.Skills.TryGetValue(parent, out var have) || have < rank) return $"needs {SkillName(parent)}";
        foreach (var barring in skill.Forbidden.Keys)
            if (character.Skills.ContainsKey(barring)) return $"not with {SkillName(barring)}";
        if (character.SkillCredits < skill.Credits) return $"{skill.Credits} credits";
        return null;
    }

    private void TellTrainable(Connection client, SavedCharacter character, string word = "")
    {
        if (_world is null) return;
        var open = _world.Population.Skills.Values.Where(s => CannotTrain(character, s) is null &&
                (word.Length == 0 || s.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.Credits).ThenBy(s => s.Name).ToList();
        var soon = _world.Population.Skills.Values
            .Where(s => !character.Skills.ContainsKey(s.Id) && !s.NotTrainableByPlayer && !s.Hidden && (s.Species == 0 || s.Species == (uint)character.Species) &&
                        (word.Length == 0 || s.Name.Contains(word, StringComparison.OrdinalIgnoreCase)) &&
                        CannotTrain(character, s) is { } why && (why.StartsWith("level ") || why.EndsWith(" credits")) &&
                        s.Level <= character.Level + 5)
            .OrderBy(s => s.Level).ThenBy(s => s.Name).Take(6).ToList();
        client.Send(Script2002.Chat(open.Count == 0
            ? $"You can train no new skill{(word.Length > 0 ? $" named like \"{word}\"" : "")} right now ({character.SkillCredits} skill credit(s))."
            : $"You can train now ({character.SkillCredits} credit(s)): " + string.Join(", ", open.Take(12).Select(s => $"{s.Name} ({s.Credits})")) +
              (open.Count > 12 ? $", and {open.Count - 12} more (@trainable WORD searches)" : "") + ". Train them in the Skills window.", 8));
        if (soon.Count > 0)
            client.Send(Script2002.Chat("Soon: " + string.Join(", ", soon.Select(s => $"{s.Name} ({CannotTrain(character, s)})")) + ".", 8));
    }

    private bool HandleTrainerCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (client.Playing is not { } character) return false;
        if (Word(command, "@skills") is { } skillsWord) { TellSkills(client, character, skillsWord); return true; }
        if (Word(command, "@raise") is { } raiseWords) { RaiseByChat(client, character, raiseWords); return true; }
        if (Word(command, "@trainable") is not { } word) return false;
        TellTrainable(client, character, word);
        return true;
    }

    /// <summary>What follows a chat command ("" for none), or null when the text is another command.</summary>
    private static string? Word(string command, string name) =>
        command.Equals(name, StringComparison.OrdinalIgnoreCase) ? "" :
        command.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase) ? command[(name.Length + 1)..].Trim() : null;

    /// <summary>The trained skills a word names: the exact name first, else every name containing it.</summary>
    private List<SkillDefinition> TrainedNamed(SavedCharacter character, string word)
    {
        var known = character.Skills.Keys.Select(id => _world!.Population.Skills.GetValueOrDefault(id)).OfType<SkillDefinition>().ToList();
        var exact = known.Where(s => s.Name.Equals(word, StringComparison.OrdinalIgnoreCase)).ToList();
        return exact.Count > 0 ? exact : known.Where(s => s.Name.Contains(word, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary><c>@skills [WORD]</c>: the trained skills, their rank and what the next rank costs in experience.</summary>
    private void TellSkills(Connection client, SavedCharacter character, string word)
    {
        if (_world is null) return;
        var skills = (word.Length > 0 ? TrainedNamed(character, word) : TrainedNamed(character, ""))
            .OrderBy(s => s.Name).ToList();
        if (skills.Count == 0) { client.Send(Script2002.Chat(word.Length > 0 ? $"You have trained no skill named like \"{word}\"." : "You have trained no skills yet (@trainable).", 8)); return; }
        string Next(SkillDefinition s) =>
            character.UntrainingSkill == s.Id ? "being untrained" :
            s.CannotRaise ? "cannot be raised" :
            TableFor(s)?.CostToRaise(SpentOn(character, s), s.Cap) is { } cost ? $"next rank {cost} xp" : "highest rank";
        client.Send(Script2002.Chat($"Your skills ({character.AvailableExperience} experience to spend; @raise NAME [TIMES]): " +
            string.Join(", ", skills.Take(24).Select(s => $"{s.Name} {character.Skills[s.Id]} ({Next(s)})")) +
            (skills.Count > 24 ? $", and {skills.Count - 24} more (@skills WORD)." : "."), 8));
    }

    /// <summary>
    /// <c>@raise NAME [TIMES]</c>: raises a trained skill with available experience, by the Skills window's own rules
    /// (<see cref="RaiseSkill"/>: the installed advancement table's price, up to the skill's highest rank), once or up to 50 times.
    /// </summary>
    private void RaiseByChat(Connection client, SavedCharacter character, string words)
    {
        if (_world is null) return;
        if (words.Length == 0) { client.Send(Script2002.Chat("@raise NAME [TIMES]: raises a skill you have trained (@skills lists them).", 8)); return; }
        // A last number is how many times, unless it is part of the skill's own name.
        var times = 1;
        var found = TrainedNamed(character, words);
        var parts = words.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!found.Any(s => s.Name.Equals(words, StringComparison.OrdinalIgnoreCase)) && parts.Length > 1 && int.TryParse(parts[^1], out var n) &&
            TrainedNamed(character, string.Join(' ', parts[..^1])) is { Count: > 0 } named)
        { found = named; times = Math.Clamp(n, 1, 50); words = string.Join(' ', parts[..^1]); }
        if (found.Count == 0) { client.Send(Script2002.Chat($"You have trained no skill named like \"{words}\" (@skills lists yours).", 8)); return; }
        if (found.Count > 1)
        {
            client.Send(Script2002.Chat($"Which one? {string.Join(", ", found.Take(10).Select(s => s.Name))}.", 8));
            return;
        }
        var skill = found[0];
        var before = character.Skills[skill.Id];
        ulong paid = 0; string? stop = null;
        for (var i = 0; i < times; i++)
        {
            var available = character.AvailableExperience;
            var (error, _) = RaiseSkill(character, skill);
            if (error is not null) { stop = error; break; }
            paid += available - character.AvailableExperience;
        }
        if (paid > 0)
        {
            _characters.Save();
            SendSkills(client);
            Script2002.SendExperience(client, character);
            client.Send(Script2002.Chat($"{skill.Name} is now rank {character.Skills[skill.Id]} (from {before}; {paid} experience spent, {character.AvailableExperience} left)." +
                (stop is not null ? $" {stop}" : ""), 8));
        }
        else client.Send(Script2002.Chat(stop ?? $"{skill.Name} was not raised.", 8));
    }
}
