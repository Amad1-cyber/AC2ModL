// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// The attack techniques on the quickslot bar (0.4.60, your "enable to drag skills to the quickslot of what the attacks are
/// available techniques"). The 2002 game uses skills only from the bar (CLIENT-NOTES-2002: its skills window can train, raise
/// and untrain, nothing else), and a technique trained there stayed off the bar until dragged onto it. Now a technique the
/// character trains goes into the first empty slot at once; at world entry, a trained technique that has never been on the
/// bar is put there too (one taken off the bar stays off); <c>@quickslots</c> lists the techniques and puts back any missing.
/// Dragging still works as before (SetShortcut).
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>An attack technique: an active skill with its own motion that harms its target (ActiveFlags 0x400).</summary>
    private bool IsTechnique(uint id) =>
        _world?.Population.Skills.TryGetValue(id, out var skill) == true && skill is { Behavior: not 0, Hidden: false } && (skill.ActiveFlags & 0x400) != 0;

    /// <summary>The bar the player sees becomes theirs (the species' basic attacks while they never changed it).</summary>
    private static void OwnBar(SavedCharacter character)
    {
        if (character.HotbarCustomized) return;
        for (uint s = 0; s < Script2002.HotbarSlots; s++)
            if (Script2002.ShortcutIn(character, s) is { } starter) character.Hotbar[s] = starter;
        character.HotbarCustomized = true;
    }

    /// <summary>
    /// Puts trained techniques that are not on the bar into its first empty slots: those never offered before, or with
    /// <paramref name="again"/> every one (the species' basic attacks included). Returns each placed skill and its slot.
    /// </summary>
    private List<(uint Skill, uint Slot)> OfferTechniques(SavedCharacter character, bool again = false)
    {
        var placed = new List<(uint, uint)>();
        var starters = Script2002.StarterSkills(character.Species);
        var onBar = Enumerable.Range(0, Script2002.HotbarSlots).Select(s => Script2002.ShortcutIn(character, (uint)s))
            .Where(s => s?.Kind == SavedShortcut.Skill).Select(s => (uint)s!.Value).ToHashSet();
        var wanted = character.Skills.Keys
            .Where(id => IsTechnique(id) && !onBar.Contains(id) && (again || !starters.Contains(id) && !character.QuickslotsOffered.Contains(id)))
            .OrderBy(id => _world!.Population.Skills[id].Level).ThenBy(id => id).ToList();
        if (wanted.Count == 0) return placed;
        OwnBar(character);
        foreach (var id in wanted)
        {
            if (!character.QuickslotsOffered.Contains(id)) character.QuickslotsOffered.Add(id);
            var free = Enumerable.Range(0, Script2002.HotbarSlots).Select(s => (uint)s).Where(s => !character.Hotbar.ContainsKey(s)).Cast<uint?>().FirstOrDefault();
            if (free is not { } slot) break;
            character.Hotbar[slot] = new SavedShortcut { Kind = SavedShortcut.Skill, Value = id };
            placed.Add((id, slot));
        }
        return placed;
    }

    /// <summary>"Unpredictable Blow (slot 4), Backstab (slot 5)".</summary>
    private string Placed(IEnumerable<(uint Skill, uint Slot)> placed) =>
        string.Join(", ", placed.Select(p => $"{SkillName(p.Skill)} (slot {p.Slot + 1})"));

    /// <summary>After training: a new technique goes on the bar, and the game is sent the bar again.</summary>
    private void OfferTrainedTechnique(Connection client, SavedCharacter character)
    {
        var placed = OfferTechniques(character);
        if (placed.Count == 0) return;
        _characters.Save();
        client.Send(Script2002.Initialize(character));
        client.Send(Script2002.Chat($"On your quickslot bar: {Placed(placed)}. Click it with an enemy selected to use it.", 8));
    }

    /// <summary><c>@quickslots</c>: the trained techniques, and any missing put back on the bar.</summary>
    private bool HandleQuickslotsCommand(Connection client, string text)
    {
        if (!text.Trim().Equals("@quickslots", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } character || _world is null) return false;
        var placed = OfferTechniques(character, again: true);
        if (placed.Count > 0) { _characters.Save(); client.Send(Script2002.Initialize(character)); }
        var techniques = character.Skills.Keys.Where(IsTechnique).OrderBy(id => _world.Population.Skills[id].Level).ThenBy(id => id).ToList();
        string Where(uint id) => Enumerable.Range(0, Script2002.HotbarSlots).FirstOrDefault(s => Script2002.ShortcutIn(character, (uint)s) is { Kind: SavedShortcut.Skill } sc && sc.Value == id, -1) is var s and >= 0 ? $"slot {s + 1}" : "not on the bar";
        client.Send(Script2002.Chat(techniques.Count == 0 ? "You have trained no attack techniques yet: train them in the skills window."
            : $"Your attack techniques: {string.Join(", ", techniques.Select(id => $"{SkillName(id)} ({Where(id)})"))}." +
              (placed.Count > 0 ? $" Put back on the bar: {Placed(placed)}." : " All are on the bar.") +
              " Train more in the skills window; each goes on the bar by itself. Drag a skill from the skills window to any slot to move it.", 8));
        return true;
    }
}
