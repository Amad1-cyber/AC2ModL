// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Creature trophies for crafting (0.4.73, your "Creature trophies used in crafting"). 133 of the game's own recipes (Crafting.cs)
/// call for one trophy each (a Mimbu Scarab for a Rune Bow, Reaper Horns for an Archmage Staff, a Reedshark Plate for a Knight's
/// Sword); 13 of those 17 trophies drop from the captured loot tables, and four never dropped anywhere (Crone's Bottle, Mimbu Scarab,
/// Moarsman Claws, Nefane Shell), so their recipes could not be made. Now every creature has a <see cref="TrophyChance"/> chance to
/// leave one trophy of its own kind as well: a trophy's kind is its name without its last word ("Mimbu" of "Mimbu Scarab", "Crone"
/// of "Crone's Bottle", "Phyntos Wasp" of "Phyntos Wasp Wings"), found in the creature's name. <c>@trophies</c> lists the trophies
/// carried and the recipes each one serves.
/// </summary>
internal sealed partial class GameServer
{
    internal const double TrophyChance = 0.15;
    private Dictionary<uint, (string Kind, SavedItem Template, List<string> Recipes)>? _trophies;
    private bool? _trophyForced; // @trophy always|never|chance (a development aid)

    /// <summary>The trophies the recipes call for, by entity, with their kind and the recipes they serve.</summary>
    private Dictionary<uint, (string Kind, SavedItem Template, List<string> Recipes)> Trophies
    {
        get
        {
            if (_trophies is not null) return _trophies;
            _trophies = new();
            if (_world is null) return _trophies;
            var templates = _world.Population.ItemTemplates;
            foreach (var recipe in _world.Population.Crafting.Recipes.Values)
                foreach (var ingredient in recipe.Ingredients.Where(i => i.Trait == 0))
                    foreach (var entity in ingredient.Items)
                    {
                        if (!templates.TryGetValue(entity, out var template) || template.Mask != 0 || template.CraftTrait != 0) continue;
                        if (!_trophies.TryGetValue(entity, out var known))
                            _trophies[entity] = known = (CraftTrophySource(entity, template.Name), template, new List<string>());
                        if (!known.Recipes.Contains(recipe.Name)) known.Recipes.Add(recipe.Name);
                    }
            var creatures = _world.Population.Actors.Values.Where(a => a.IsCreature).Select(a => a.Name).ToList();
            int Of(string kind) => creatures.Count(n => System.Text.RegularExpressions.Regex.IsMatch(n, $@"\b{System.Text.RegularExpressions.Regex.Escape(kind)}\b",
                                                                                                        System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            // A trophy of a kind this world does not have (Cloud Tyrant Blood: no Cloud Tyrants) falls from its kin sharing the kind's last
            // word (any Tyrant), so every recipe that calls for one can be made (0.5.3).
            var standIns = new List<string>();
            foreach (var (entity, trophy) in _trophies.ToList())
                if (TrophySourceKind(entity, trophy.Template.Name, Of) is var kind && kind != trophy.Kind)
                {
                    _trophies[entity] = trophy with { Kind = kind };
                    standIns.Add($"{trophy.Template.Name} from any {kind}");
                }
            Log.Info($"Trophies of kinds this world lacks: {(standIns.Count > 0 ? string.Join(", ", standIns) + " (their kin)" : "none")}; Slithis Scale from Thornlings (Kingsland's stand-in).");
            Log.Info($"Trophies: {_trophies.Count} creature trophies serve {_world.Population.Crafting.Recipes.Values.Count(r => r.Ingredients.Any(i => i.Trait == 0))} recipes; " +
                     $"each creature leaves one of its own kind {TrophyChance:P0} of the time (" +
                     string.Join(", ", _trophies.Values.Select(t => t.Kind).Distinct().OrderBy(k => k).Select(k => $"{k}: {Of(k)} creatures")) + ").");
            return _trophies;
        }
    }

    /// <summary>A trophy's kind: its name without its last word, and without a possessive ("Crone's Bottle": Crone).</summary>
    internal static string TrophyKind(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kind = words.Length > 1 ? string.Join(' ', words[..^1]) : name;
        return kind.EndsWith("'s", StringComparison.Ordinal) ? kind[..^2] : kind;
    }

    /// <summary>
    /// The kind of creature that leaves a trophy: its own (<see cref="CraftTrophySource"/>), or, when the world has none of it, its kin
    /// sharing the kind's last word (Cloud Tyrant Blood: any Tyrant; 0.5.3). <paramref name="creaturesOf"/> counts a kind's creatures.
    /// </summary>
    internal static string TrophySourceKind(uint entity, string name, Func<string, int> creaturesOf)
    {
        var kind = CraftTrophySource(entity, name);
        return creaturesOf(kind) == 0 && kind.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } words && creaturesOf(words[^1]) > 0
            ? words[^1] : kind;
    }

    internal static string CraftTrophySource(uint entity, string name) => entity switch
    {
        0x47001164 => "Crone",
        0x47001170 => "Blood Shreth",
        0x47001177 => "Marsh Armoredillo",
        0x470010B4 or 0x470010F0 => "Gurog",
        0x470010AD => "Tyrant",
        // No Slithis in the 2002 world (the captures saw only the later Slithis Tendrils and Pods): Kingsland's stand-in, the plant-kin
        // Thornlings, leave their scales (0.5.3), so the Enhance Shield Armor Level recipes can be made.
        0x470011F8 => "Thornling",
        _ => TrophyKind(name),
    };

    /// <summary>A trophy of this creature's kind, by chance, or null.</summary>
    private SavedItem? RollTrophy(WorldActor actor)
    {
        if (_trophyForced == false || !actor.IsCreature) return null;
        var mine = Trophies.Values.Where(t => System.Text.RegularExpressions.Regex.IsMatch(actor.Name, $@"\b{System.Text.RegularExpressions.Regex.Escape(t.Kind)}\b",
                                                  System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        if (mine.Count == 0 || _trophyForced != true && Random.Shared.NextDouble() >= TrophyChance) return null;
        return mine[Random.Shared.Next(mine.Count)].Template;
    }

    private bool HandleTrophyCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || client.Playing is not { } character) return false;
        if (words.Length == 2 && words[0].Equals("@trophy", StringComparison.OrdinalIgnoreCase) && DevFor(client))
        {
            _trophyForced = words[1].ToLowerInvariant() switch { "always" => true, "never" => false, _ => null };
            client.Send(Script2002.Chat($"Trophies: {(_trophyForced is null ? $"{TrophyChance:P0} of kills" : _trophyForced == true ? "every kill of a trophy's kind" : "none")} (development aid).", 8));
            return true;
        }
        if (words.Length != 1 || !words[0].Equals("@trophies", StringComparison.OrdinalIgnoreCase)) return false;
        var carried = character.Items.Where(i => Trophies.ContainsKey(i.Entity)).GroupBy(i => i.Entity).ToList();
        if (carried.Count == 0)
        {
            client.Send(Script2002.Chat($"You carry no trophies. Creatures leave their own kind's ({string.Join(", ", Trophies.Values.Select(t => t.Kind).Distinct().OrderBy(k => k))}); " +
                                        "the crafting recipes call for them (@recipes WORD, @recipe ID).", 8));
            return true;
        }
        client.Send(Script2002.Chat("Your trophies: " + string.Join("; ", carried.Select(g =>
        {
            var trophy = Trophies[g.Key];
            var count = g.Sum(i => (long)Math.Max(1, i.Quantity));
            return $"{trophy.Template.Name} x{count}, for {string.Join(", ", trophy.Recipes.Take(4))}{(trophy.Recipes.Count > 4 ? $" and {trophy.Recipes.Count - 4} more" : "")}";
        })) + ".", 8));
        return true;
    }
}
