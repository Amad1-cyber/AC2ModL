using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Training, raising and untraining skills. The rules follow the installed game data: a skill's cost in skill credits,
/// the level and the skills it needs or cannot be trained with, its flags, its highest rank, and the advancement table
/// that says how much experience each rank takes. Raising spends the character's available experience.
/// </summary>
internal sealed partial class GameServer
{
    private SkillAdvancement? TableFor(SkillDefinition skill) =>
        _world?.Population.SkillAdvancement.GetValueOrDefault(skill.Curve);

    private IEnumerable<SkillDefinition> KnownSkills(SavedCharacter character) => character.Skills.Keys
        .Select(id => _world!.Population.Skills.GetValueOrDefault(id)).OfType<SkillDefinition>();

    /// <summary>
    /// A new character's skills from the Legions character-creation matrix (LegionsStarters.cs): the combat attack and defense
    /// skills, the species' auto-attacks and its techniques, Lifestone Recall. Until this the Empyrean and the Drudge were given
    /// the Tumerok's three techniques (the 2002 fallback), which they cannot use: their skills window and quickslot bar held
    /// skills of another race. Those wrong grants are taken back here. Every skill granted counts as already offered to the
    /// quickslot bar, so the auto-attacks do not crowd it.
    /// </summary>
    private void GrantLegionsStarters(SavedCharacter character)
    {
        if (_world is null) return;
        if (character.Species is SpeciesType.Empyrean or SpeciesType.Drudge)
        {
            var barWrong = false;
            foreach (var wrong in new uint[] { 0x2CC, 0x316, 0x2A0 })
            {
                character.Skills.Remove(wrong); character.SkillExperience.Remove(wrong);
                barWrong |= character.Hotbar.Values.Any(h => h.Kind == SavedShortcut.Skill && h.Value == wrong);
            }
            // A bar that held them starts over with the species' own techniques in its first slots.
            if (barWrong) { character.Hotbar = new(); character.HotbarCustomized = false; }
        }
        foreach (var (id, _) in LegionsStarters.Skills(character.Species))
        {
            if (!_world.Population.Skills.ContainsKey(id)) continue;
            character.Skills.TryAdd(id, 1);
            if (!character.QuickslotsOffered.Contains(id)) character.QuickslotsOffered.Add(id);
        }
    }

    private string? ProfessionRefusal(SavedCharacter character, SkillDefinition skill) =>
        ProfessionRules.Refusal((uint)character.Species, KnownSkills(character), skill);

    private void RefreshProfession(SavedCharacter character) => character.ProfessionMastery =
        KnownSkills(character).Where(s => s.IsProfessionAdept && s.NativeSpecies == (uint)character.Species)
            .Select(s => character.Skills[s.Id]).DefaultIfEmpty(0u).Max();

    /// <summary>Experience spent on a skill the character has trained.</summary>
    private ulong SpentOn(SavedCharacter character, SkillDefinition skill)
    {
        if (character.SkillExperience.TryGetValue(skill.Id, out var spent)) return spent;
        return TableFor(skill) is { } table && character.Skills.TryGetValue(skill.Id, out var rank) ? table.SpentAt(rank) : 0;
    }

    /// <summary>Records the experience spent on a skill and sets its rank to what that experience pays for.</summary>
    private void SetSpent(SavedCharacter character, SkillDefinition skill, ulong spent)
    {
        character.SkillExperience[skill.Id] = spent;
        character.Skills[skill.Id] = TableFor(skill)?.RankFor(spent, skill.Cap) ?? 1;
        RefreshProfession(character);
    }

    private string SkillName(uint id) => _world?.Population.Skills.TryGetValue(id, out var skill) == true ? skill.Name : $"skill {id:X}";

    private SkillDefinition? TrainedSkillThatNeeds(SavedCharacter character, SkillDefinition skill) =>
        character.Skills.Keys
            .Select(id => _world!.Population.Skills.GetValueOrDefault(id))
            .FirstOrDefault(other => other is not null && other.Id != skill.Id && other.Required.ContainsKey(skill.Id));

    /// <summary>The three skill requests the skills window makes: train (0x82140002), untrain (0x82140007) and raise (0x8214000C).</summary>
    private void ChangeSkill(Connection client, uint function, uint id)
    {
        var character = client.Playing!;
        if (_world?.Population.Skills.TryGetValue(id, out var skill) != true || skill is null)
        { client.Send(Script2002.Chat("That skill is unavailable in these game files.")); return; }
        var (error, info) = function switch
        {
            0x82140002 => TrainSkill(character, skill),
            0x82140007 => UntrainSkill(character, skill),
            0x8214000C => RaiseSkill(character, skill),
            _ => ("Unsupported skill request.", null)
        };
        if (error is not null)
        {
            // A rejection must also release the panel's pending update and restore its authoritative XP/rank.
            SendSkills(client); Script2002.SendExperience(client, character);
            client.Send(Script2002.Chat(error, 8)); return;
        }
        RefreshProfession(character);
        _characters.Save();
        SendSkills(client);
        Script2002.SendExperience(client, character);
        if (info is not null) client.Send(Script2002.Chat(info, 8));
        if (function == 0x82140002) OfferTrainedTechnique(client, character); // a trained technique goes on the bar (QuickslotGameplay.cs)
    }

    private (string? Error, string? Info) TrainSkill(SavedCharacter character, SkillDefinition skill)
    {
        if (character.Skills.ContainsKey(skill.Id)) return ("You already know this skill.", null);
        if (skill.NotTrainableByPlayer || skill.Name.Equals("Monster Skill", StringComparison.OrdinalIgnoreCase)) // a creatures' template (CannotTrain)
            return ("This skill cannot be trained; it comes from an item, a creature or a quest.", null);
        foreach (var barring in skill.Forbidden.Keys)
            if (character.Skills.ContainsKey(barring))
                return ($"{skill.Name} cannot be trained together with {SkillName(barring)}.", null);
        if (ProfessionRefusal(character, skill) is { } professionError) return (professionError, null);
        if (character.Level < skill.Level) return ($"{skill.Name} needs level {skill.Level}.", null);
        foreach (var (parent, rank) in skill.Required)
        {
            if (character.UntrainingSkill == parent)
                return ($"{SkillName(parent)} is being untrained; cancel that before training {skill.Name}.", null);
            if (!character.Skills.TryGetValue(parent, out var have) || have < rank)
                return ($"Train {SkillName(parent)} before {skill.Name}.", null);
        }
        if (character.SkillCredits < skill.Credits) return ($"{skill.Name} costs {skill.Credits} skill credit(s).", null);
        character.SkillCredits -= skill.Credits;
        character.Skills[skill.Id] = 1;
        character.SkillExperience[skill.Id] = 0;
        return (null, $"You have trained {skill.Name}.");
    }

    private (string? Error, string? Info) RaiseSkill(SavedCharacter character, SkillDefinition skill)
    {
        if (character.UntrainingSkill == skill.Id) return ($"{skill.Name} is being untrained.", null);
        if (!character.Skills.ContainsKey(skill.Id)) return ("Train this skill before raising it.", null);
        if (skill.CannotRaise) return ("This skill cannot be raised by spending experience.", null);
        if (TableFor(skill) is not { } table) return ("This skill's advancement table is missing from the installed game files.", null);
        var spent = SpentOn(character, skill);
        if (table.CostToRaise(spent, skill.Cap) is not { } cost) return ($"{skill.Name} is already at its highest rank.", null);
        if (character.AvailableExperience < cost)
            return ($"Raising {skill.Name} costs {cost} experience; you have {character.AvailableExperience} available.", null);
        character.AvailableExperience -= cost;
        SetSpent(character, skill, spent + cost);
        return (null, $"{skill.Name} is now rank {character.Skills[skill.Id]}.");
    }

    /// <summary>
    /// A skill nothing has been spent on is untrained at once and its credits come back. One with experience in it is
    /// untrained over time: experience the character earns pays back what was spent (see <see cref="RepayUntraining"/>).
    /// </summary>
    private (string? Error, string? Info) UntrainSkill(SavedCharacter character, SkillDefinition skill)
    {
        if (!character.Skills.ContainsKey(skill.Id)) return ("You have not learned this skill.", null);
        if (!skill.Untrainable) return ("This skill cannot be untrained.", null);
        if (character.UntrainingSkill == skill.Id) return ($"{skill.Name} is already being untrained.", null);
        if (character.UntrainingSkill != 0)
            return ($"{SkillName(character.UntrainingSkill)} is being untrained; only one skill can be at a time. Cancel that first.", null);
        if (TrainedSkillThatNeeds(character, skill) is { } dependent)
            return ($"{dependent.Name} depends on {skill.Name}; untrain it first.", null);
        var spent = SpentOn(character, skill);
        if (spent == 0)
        {
            character.Skills.Remove(skill.Id);
            character.SkillExperience.Remove(skill.Id);
            character.SkillCredits += skill.Credits;
            return (null, $"{skill.Name} is untrained and its {skill.Credits} skill credit(s) are yours again.");
        }
        character.SkillExperience[skill.Id] = spent;
        character.UntrainingSkill = skill.Id;
        return (null, $"You begin untraining {skill.Name}. Once you have earned {spent} more experience it finishes, " +
                      "and the experience and skill credits you spent on it are yours again. Until then you cannot use it.");
    }

    /// <summary>The skills window's cancel button (0x82140001): stops an untraining; what was paid back stays paid back.</summary>
    private void CancelUntraining(Connection client)
    {
        var character = client.Playing!;
        if (character.UntrainingSkill == 0) { client.Send(Script2002.Chat("No skill is being untrained.")); return; }
        var name = SkillName(character.UntrainingSkill);
        character.UntrainingSkill = 0;
        _characters.Save();
        SendSkills(client);
        client.Send(Script2002.Chat($"You stop untraining {name}. Experience already paid back stays with you.", 8));
    }

    /// <summary>
    /// While a skill is being untrained, experience the character earns goes to pay back what was spent on it, one for
    /// one, before it counts towards levels. The paid-back part can be spent again at once. When nothing is left the
    /// skill is gone and its credits return. Returns how much of <paramref name="amount"/> was used to pay back.
    /// </summary>
    private uint RepayUntraining(Connection? client, SavedCharacter character, uint amount)
    {
        if (character.UntrainingSkill == 0) return 0;
        if (_world?.Population.Skills.TryGetValue(character.UntrainingSkill, out var skill) != true || skill is null ||
            !character.Skills.ContainsKey(skill.Id))
        {
            character.UntrainingSkill = 0; // the skill is no longer in the game data or no longer learned
            return 0;
        }
        var spent = character.SkillExperience.GetValueOrDefault(skill.Id);
        var paid = (uint)Math.Min(amount, spent);
        spent -= paid;
        if (spent == 0)
        {
            character.UntrainingSkill = 0;
            character.Skills.Remove(skill.Id);
            character.SkillExperience.Remove(skill.Id);
            character.SkillCredits += skill.Credits;
            client?.Send(Script2002.Chat($"{skill.Name} is untrained. The experience and {skill.Credits} skill credit(s) you spent on it are yours again.", 8));
        }
        else SetSpent(character, skill, spent);
        RefreshProfession(character);
        if (client is not null) SendSkills(client);
        return paid;
    }
}
