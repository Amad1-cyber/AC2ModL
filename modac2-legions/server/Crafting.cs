// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed record CraftIngredient(uint Trait, uint Amount, uint[] Items, string Description)
{
    internal uint Ordinal { get; init; }
    internal uint EquipmentClass { get; init; }
    /// <summary>More item classes the ingredient takes besides <see cref="EquipmentClass"/> (a Legions recipe may name several: armour, weapon, shield).</summary>
    internal uint[] OtherClasses { get; init; } = [];
    /// <summary>A Legions ingredient its outcome does not destroy (a tool the craft needs and leaves in the backpack).</summary>
    internal bool Kept { get; init; }
    /// <summary>
    /// A Legions ingredient whose amount follows the level chosen with the Craft tab's spinner (Ingredient IsDynamicStackSize: its
    /// m_stackMappingTable), by level from <see cref="AmountFrom"/>; empty for a fixed amount (<see cref="Amount"/>).
    /// </summary>
    internal ulong[] AmountByLevel { get; init; } = [];
    internal uint AmountFrom { get; init; } = 1;
    internal uint AmountAt(uint level) => AmountByLevel.Length == 0 ? Amount
        : (uint)Math.Min(CraftCatalog.MaximumStack, AmountByLevel[Math.Clamp((int)level - (int)AmountFrom, 0, AmountByLevel.Length - 1)]);
    internal bool Accepts(SavedItem item) => item.Equipped == 0 && item.Quest == 0 && item.Quantity > 0 &&
        !GameServer.IsManual(item) && (Trait != 0 ? item.CraftTrait == Trait && item.CraftTraitAmount > 0 :
            Items.Contains(item.Entity) || EquipmentClass != 0 && GameServer.FitsCraftClass(item, EquipmentClass) ||
            OtherClasses.Any(c => GameServer.FitsCraftClass(item, c)));

    internal uint Rating(SavedItem item) => Trait == 0 ? 1 : item.MaterialRating;
}
internal sealed record CraftProduct(uint Entity, uint Quantity);
internal sealed record CraftRecipe(uint Id, string Class, string Name, string Description, uint Level, uint Gold,
    CraftIngredient[] Ingredients, CraftProduct[] Products, uint[] Unlocks, int Quality)
{
    internal string Subject { get; init; } = "";
    internal uint CraftSkillId { get; init; }
    internal string? UnavailableReason { get; init; }
    internal string? CraftVocation { get; init; }
    /// <summary>A Legions recipe's own craft experience (its IsFixedCraftXP amount), or 0: then its own table or its skill's default table gives it.</summary>
    internal uint CraftExperience { get; init; }
    /// <summary>A Legions recipe's own craft experience by level (IsDynamicCraftXP: m_craftXPMappingTable), from <see cref="CraftExperienceFrom"/>.</summary>
    internal ulong[] CraftExperienceTable { get; init; } = [];
    internal uint CraftExperienceFrom { get; init; } = 1;
    internal CraftOperation Operation { get; init; } = CraftOperation.Create;
    internal uint UseLimit { get; init; } = uint.MaxValue;
    /// <summary>
    /// The 2002 recipe's mutation (0.5.3): the properties its MutateRecipeAction's BiasProfile names that Kingsland supports
    /// (<see cref="RetailItemProperties"/>), and the profile's quality (50 to 500). Every successful craft carries one of them.
    /// </summary>
    internal PropertyFamily[] MutationFamilies { get; init; } = [];
    internal uint MutationQuality { get; init; }
    /// <summary>The 2002 recipe's superior outcome's crafted bonuses (<c>Eff_Crafted*Mod</c>: "Fortification", "Bloodthirst"), percent and seconds.</summary>
    internal CraftItemEffect[] SuperiorEffects { get; init; } = [];
    internal uint[] SlotOrdinals => Ingredients.Select((ingredient, index) => ingredient.Ordinal == 0 ? (uint)index + 1 : ingredient.Ordinal).ToArray();
    /// <summary>
    /// A Legions recipe whose success makes one of several things (the Practice recipes: a weighted table of practice weapons or
    /// armour): each choice with its weight. <see cref="Products"/> is the first; a craft draws one (<see cref="Drawn"/>).
    /// </summary>
    internal (CraftProduct[] Products, float Weight)[] ProductChoices { get; init; } = [];

    /// <summary>The recipe with its product drawn from <see cref="ProductChoices"/> by weight (itself when it has one product).</summary>
    internal CraftRecipe Drawn(Random random)
    {
        if (ProductChoices.Length < 2) return this;
        var roll = random.NextDouble() * ProductChoices.Sum(c => Math.Max(0, c.Weight));
        foreach (var (products, weight) in ProductChoices)
        {
            roll -= Math.Max(0, weight);
            if (roll <= 0) return this with { Products = products };
        }
        return this with { Products = ProductChoices[^1].Products };
    }

    /// <summary>A Legions recipe's spinner: the range of levels the Craft tab lets the crafter choose (0 to 0 when it has none).</summary>
    internal uint SpinnerMin { get; init; }
    internal uint SpinnerMax { get; init; }

    /// <summary>
    /// The recipe as made at the level the crafter chose with the spinner (its least when none was sent): each dynamic ingredient's
    /// amount at that level, and the ingredients that level does not need left out.
    /// </summary>
    internal CraftRecipe AtLevel(uint? spinner)
    {
        if (Ingredients.All(i => i.AmountByLevel.Length == 0)) return this;
        var level = SpinnerMax == 0 ? spinner ?? 1 : Math.Clamp(spinner ?? SpinnerMin, SpinnerMin, SpinnerMax);
        return this with { Ingredients = Ingredients.Select(i => i.AmountByLevel.Length == 0 ? i : i with { Amount = i.AmountAt(level) })
            .Where(i => i.Amount > 0).ToArray() };
    }
}

/// <summary>
/// The installed 2002 recipe graphs. Recipe's base is 27 words, Ingredient 12, ProduceRecipeAction 3, and
/// PlayerEffectRecipeAction 2, rather than the later reference layouts. The script class of each graph node identifies its
/// action. Kingsland uses the installed ingredient, product and category records with its own crafting progression.
/// </summary>
internal sealed class CraftCatalog
{
    public Dictionary<uint, CraftRecipe> Recipes { get; } = new();
    public Dictionary<uint, SavedItem> Materials { get; } = new();
    internal Dictionary<uint, NativeCraftSkill> NativeSkills { get; } = new();
    public HashSet<uint> InitiallyLocked { get; } = new();
    internal bool AllRecipesKnown { get; private set; }
    public int Recovered { get; private set; }
    public const uint MasteryCount = 5, MaximumStack = 10000, MaximumPurchase = 500;

    public bool Unlocked(SavedCharacter who, CraftRecipe recipe) => !InitiallyLocked.Contains(recipe.Id) || who.KnownRecipes.Contains(recipe.Id);
    internal bool IsStarterRecipe(CraftRecipe recipe) => recipe.Level == 1 && recipe.Operation.Kind == CraftKind.Create &&
        recipe.Class.StartsWith("Rcp_Starter", StringComparison.Ordinal) && !InitiallyLocked.Contains(recipe.Id);

    internal static bool HasLevelAndCharges(SavedCharacter who, CraftRecipe recipe) =>
        RecipeRequirement(who, recipe) is null;

    internal static string? RecipeRequirement(SavedCharacter who, CraftRecipe recipe)
    {
        if (recipe.UnavailableReason is { } unavailable) return unavailable;
        var level = PlayerProgression.Reachable(recipe.Level);
        if (who.Level < level) return $"requires character level {level}";
        if (who.Level > recipe.Operation.MaximumLevel) return $"requires character level {recipe.Operation.MaximumLevel} or below";
        if (who.CraftProgress.GetValueOrDefault(recipe.Id) >= recipe.UseLimit) return "no charges left";
        return null;
    }

    public uint UnitPrice(SavedItem material) => (material.CraftTrait & 0xFFFF) != 0 || (material.CraftTrait & 0xF0000000) != 0x10000000 ? 5u : 1u;
    public IEnumerable<CraftRecipe> Find(string text) => Recipes.Values.Where(r =>
        r.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || r.Class.Contains(text, StringComparison.OrdinalIgnoreCase));

    // Kingsland uses one unit per ingredient while retaining the installed recipe's slots and accepted items.
    internal bool AddRecipe(CraftRecipe recipe) => Recipes.TryAdd(recipe.Id,
        recipe with { Ingredients = recipe.Ingredients.Select(i => i with { Amount = 1 }).ToArray() });

    internal static CraftCatalog Load(DatReader portal, Func<StringInfo?, string> resolve, Func<uint, SavedItem?> item)
    {
        var result = new CraftCatalog();
        using var reader = portal.getFileReader(new DataId(0x56000005));
        var names = new WLib(reader, SectionType.VTable).byteStream.vTable.packageNameToType;
        var byPackage = names.GroupBy(p => (uint)p.Value).ToDictionary(g => g.Key, g => g.First().Key);
        var subjects = ReadSubjects(portal, resolve);
        foreach (var entity in Enumerable.Range(0x10F1, 16).Select(n => 0x47000000u | (uint)n))
            if (item(entity) is { CraftTrait: > 0, CraftTraitAmount: > 0 } material) result.Materials.TryAdd(material.CraftTrait, material);
        // The Legions data (10 December 2026, "restore the crafting recipes"): its recipe classes carry no Rcp_ names in the script
        // library, and its sixteen materials do not carry their craft trait in their own qualities (stats 800 and 801). The recipes
        // are found by their shape (LegionsRecipes) and the materials through the game's own table of craft traits (ReadTraits).
        var legions = !names.Keys.Any(k => k.StartsWith("Rcp_", StringComparison.Ordinal));
        result.AllRecipesKnown = legions;
        if (result.Materials.Count == 0)
            foreach (var (entity, _) in ReadTraits(portal).OrderBy(p => p.Value))
                if (item(entity) is { CraftTrait: > 0, CraftTraitAmount: > 0 } material) result.Materials.TryAdd(material.CraftTrait, material);
        // Why a recipe is withheld, counted for the start-up log (1 December 2026, your "restore the crafts for all specifications").
        var withheld = new Dictionary<string, List<string>>(); var diagCount = new Dictionary<string, int>();
        void Withhold(string why, string recipe) { if (!withheld.TryGetValue(why, out var list)) withheld[why] = list = new(); list.Add(recipe); }
        var graphs = legions ? LegionsRecipes(portal, byPackage, resolve)
            : names.Where(p => p.Key.StartsWith("Rcp_", StringComparison.Ordinal)).Select(p => (Name: p.Key, Record: 0x70000000u | (uint)p.Value, Members: (List<WStateMember>?)null));
        foreach (var (name, record, read) in graphs)
        {
            var did = new DataId(record);
            var members = read;
            if (members is null && (!portal.contains(did) || (members = WState.Read(portal.readFileBytes(did))) is not { Count: > 0 })) continue;
            result.Recovered++;
            var nodes = members!.ToDictionary(m => m.Id);
            // The Legions recipe has one word more than the 2002 one, its own icon at word 2; without it the two read alike.
            var root = legions ? [.. members[0].Fields[..2], .. members[0].Fields[3..]] : members[0].Fields;
            // MODAC2_DIAG_RECIPE=Word,Word: the graph of each recipe whose class name holds a word (the first two of each), for the recipes
            // the loader withholds (tools, refining, improvement, dyeing).
            if (Environment.GetEnvironmentVariable("MODAC2_DIAG_RECIPE") is { Length: > 0 } diag)
                foreach (var word in diag.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (name.Contains(word, StringComparison.OrdinalIgnoreCase) && diagCount.GetValueOrDefault(word) < 2)
                    {
                        diagCount[word] = diagCount.GetValueOrDefault(word) + 1;
                        Log.Info($"Recipe graph {name} (record 0x{did.id:X8}, {members.Count} nodes):");
                        foreach (var m in members)
                            Log.Info($"   node {m.Id:X}: package 0x{m.Package:X}{(m.IsReference ? $" -> reference {m.Extra:X8}" : "")} fields [{string.Join(' ', m.Fields.Take(16).Select(f => f.ToString("X")))}]" +
                                     $"{(m.Hash is null ? "" : $" hash {{{string.Join(' ', m.Hash.Take(6).Select(p => $"{p.Key:X}:{p.Value:X}"))}}}({m.Hash.Count})")}" +
                                     $"{(m.Native is null ? "" : $" native [{string.Join(' ', m.Native.Take(10).Select(f => f.ToString("X")))}]")}{(m.Text is null ? "" : $" text '{resolve(m.Text)}'")}");
                    }
            if (root.Length is < 27 or > 33 || root[0] == 0 || root[9] > 100 || root[25] > 1_000_000)
            { Withhold("unsupported recipe header", name); continue; }
            var kind = CraftOperation.KindOf(name);
            uint[] List(uint reference) => nodes.GetValueOrDefault(reference)?.Native is { Length: > 0 } list &&
                list[0] == list.Length - 1 ? list[1..] : [];
            var ingredients = new List<CraftIngredient>();
            var valid = true; var why = "an ingredient the server cannot supply";
            foreach (var reference in List(root[3]))
            {
                if (nodes.GetValueOrDefault(reference) is not { Package: 0x1D4, Fields.Length: 12 } ingredient)
                { valid = false; why = "an ingredient of an unknown layout"; break; }
                var words = ingredient.Fields;
                var allowed = nodes.GetValueOrDefault(words[7])?.Hash?.Keys.Where(id => id >> 24 == 0x47).ToArray() ?? [];
                var classes = nodes.GetValueOrDefault(words[10])?.Hash;
                var equipmentClass = classes?.Keys.SingleOrDefault() ?? 0;
                if (equipmentClass is not (0 or 0xE3E or 0xFEF or 0x1049) || words[0] != 0 || words[6] != 0 ||
                    (words[1] != 0 ? !result.Materials.ContainsKey(words[1]) || words[3] is 0 or > 10000
                        : (equipmentClass == 0 && !allowed.Any(id => item(id) is not null)) || words[9] is 0 or > 10000))
                {
                    valid = false;
                    why = "an ingredient the data cannot supply";
                    break;
                }
                ingredients.Add(new CraftIngredient(words[1], words[1] != 0 ? words[3] : words[9], allowed,
                    words[1] != 0 ? result.Materials[words[1]].Name : resolve(nodes.GetValueOrDefault(words[4])?.Text))
                    { Ordinal = words[2], EquipmentClass = equipmentClass });
            }
            if (!valid) { Withhold(why, name); continue; }
            if (!nodes.TryGetValue(root[2], out var checks) || checks.Hash is not { Count: > 0 } checkHash)
            { Withhold("no recipe outcomes", name); continue; }
            // The ordinary successful outcome, not the failure or superior-product branches: what an outcome makes, by the check's
            // result 1.0 first (the creation recipes' success) and then the next (2.0: the tool recipes', whose 1.0 is the failure).
            IEnumerable<WStateMember[]> OutcomesAt(uint checkReference)
            {
                if (nodes.GetValueOrDefault(checkReference) is not { Package: 0x1D0, Fields.Length: 3 } checkedOutcome ||
                    nodes.GetValueOrDefault(checkedOutcome.Fields[2])?.Hash is not { Count: > 0 } randoms) yield break;
                foreach (var outcome in randoms.Values.Select(id => nodes.GetValueOrDefault(id)).OfType<WStateMember>())
                    if (outcome is { Package: 0x1D1, Fields.Length: 3 })
                        yield return List(outcome.Fields[0]).Select(id => nodes.GetValueOrDefault(id)).OfType<WStateMember>().ToArray();
            }
            var outcomes = checkHash.OrderBy(p => BitConverter.UInt32BitsToSingle(p.Key))
                .Where(p => BitConverter.UInt32BitsToSingle(p.Key) is >= 1f and <= 2f)
                .SelectMany(p => OutcomesAt(p.Value)).ToArray();
            var products = outcomes.Select(actions => actions.Where(n => n is { Package: 0x144, Fields.Length: 3 })
                .Select(n => new CraftProduct(n.Fields[1], n.Fields[2])).ToArray()).FirstOrDefault(p => p.Length > 0) ?? [];
            if ((products.Length == 0 && kind is CraftKind.Create or CraftKind.Distill or CraftKind.Quest) ||
                products.Any(p => p.Quantity is 0 or > 10 || item(p.Entity) is null) || products.Sum(p => (long)p.Quantity) > 10)
            { Withhold(products.Length == 0 ? "makes no item" : products.Any(p => item(p.Entity) is null) ? "makes an item the data lacks" : "makes too many items", name); continue; }
            var unlocks = new List<uint>();
            foreach (var action in List(root[7]).Select(id => nodes.GetValueOrDefault(id)).Where(n => n is { Package: 0x143, Fields.Length: 2 }))
            {
                var effect = nodes.GetValueOrDefault(action!.Fields[1]);
                var value = BitConverter.UInt32BitsToSingle(action.Fields[0]);
                if (CraftOperation.EffectClass(portal, byPackage, effect).Contains("GrantRecipe") &&
                    float.IsFinite(value) && value is >= 1 and <= 10000 && value == MathF.Truncate(value)) unlocks.Add((uint)value);
            }
            var title = resolve(nodes.GetValueOrDefault(root[4])?.Text);
            if (title.Length == 0) { Withhold("no title", name); continue; }
            // The Legions data's improving recipes: the check's 1.0 is the failed attempt (the item is damaged); what the recipe does
            // is in the outcomes above it.
            var passed = legions && kind is CraftKind.Enhance or CraftKind.Boost
                ? checkHash.OrderBy(p => BitConverter.UInt32BitsToSingle(p.Key))
                    .Where(p => BitConverter.UInt32BitsToSingle(p.Key) is > 1f and <= 2f).SelectMany(p => OutcomesAt(p.Value)).ToArray()
                : outcomes;
            var operation = CraftOperation.Read(portal, kind, root, passed, nodes, legions ? byPackage : null);
            if (operation is null) { Withhold("unrecognized recipe action", name); continue; }
            // The retail mutation (0.5.3): the ordinary outcome's (the check's 1.0) MutateRecipeAction and BiasProfile, and the superior
            // outcome's (the highest check below 2.0, 1.95 in the data) crafted bonuses.
            var families = new List<PropertyFamily>(); var quality = 0u; var superior = new List<CraftItemEffect>();
            if (kind == CraftKind.Create)
            {
                var levels = checkHash.Select(p => (Key: BitConverter.UInt32BitsToSingle(p.Key), p.Value)).ToArray();
                var ordinary = levels.Where(c => c.Key == 1f).SelectMany(c => OutcomesAt(c.Value)).SelectMany(a => a).ToArray();
                foreach (var mutate in ordinary.Where(a => a is { Package: 0x142, Fields.Length: 3 }))
                    // The BiasProfile: [variance, quality now, table of biases, quality] in the 2002 data; the Legions data has a
                    // word more before the table and one after the quality.
                    if (nodes.GetValueOrDefault(mutate.Fields[2]) is { Package: 0x237, Fields.Length: 4 or 6 } bias &&
                        nodes.GetValueOrDefault(bias.Fields[^(bias.Fields.Length / 2)])?.Hash is { Count: > 0 } biased &&
                        bias.Fields[bias.Fields.Length == 6 ? 4 : 3] is > 0 and <= 1000 and var biasQuality)
                    {
                        quality = Math.Max(quality, biasQuality);
                        foreach (var key in biased.Keys)
                            if (RetailItemProperties.FamilyOfMutation(key) is { } family && !families.Contains(family)) families.Add(family);
                    }
                var better = levels.Where(c => c.Key is > 1f and < 2f).OrderByDescending(c => c.Key).Take(1)
                    .SelectMany(c => OutcomesAt(c.Value)).SelectMany(a => a);
                foreach (var applied in better.Where(a => a is { Package: 0x141, Fields.Length: 5 }))
                {
                    var reference = nodes.GetValueOrDefault(applied.Fields[3]);
                    if (reference is not { IsReference: true } || !CraftOperation.EffectClass(portal, byPackage, reference).StartsWith("Eff_Crafted", StringComparison.Ordinal) ||
                        !portal.contains(new DataId(reference.Extra)) || WState.Read(portal.readFileBytes(new DataId(reference.Extra))) is not { Count: > 0 } effect ||
                        effect[0].Fields.Length < 30) continue;
                    var stat = CraftOperation.EffectStat(effect);
                    var magnitude = BitConverter.UInt32BitsToSingle(applied.Fields[2]);
                    var seconds = BitConverter.UInt32BitsToSingle(applied.Fields[1]);
                    if (stat is 0x40258 or 0x40262 && magnitude is > 0 and <= 100 && seconds is > 0 and <= 604800 && superior.All(e => e.Stat != stat))
                        superior.Add(new CraftItemEffect(stat, magnitude, seconds));
                }
            }
            result.AddRecipe(new CraftRecipe(root[0], name, title, resolve(nodes.GetValueOrDefault(root[5])?.Text),
                kind == CraftKind.Gamble ? root[16] : kind is CraftKind.Mine or CraftKind.Purify or CraftKind.Distill ? 1u : Math.Max(1, root[9]), root[25],
                ingredients.ToArray(), products, unlocks.Distinct().ToArray(), name.Contains("Masterwork") ? 3 : name.Contains("Quality") ? 2 : 1)
                { Subject = subjects.GetValueOrDefault(root[17], ""), Operation = operation, UseLimit = root[11],
                  MutationFamilies = families.ToArray(), MutationQuality = quality, SuperiorEffects = superior.ToArray() });
        }
        if (!legions)
            result.InitiallyLocked.UnionWith(result.Recipes.Values.SelectMany(r => r.Unlocks).Where(result.Recipes.ContainsKey));
        // MODAC2_DIAG_RECIPES=1: every supported recipe with its ingredients (which call for named items, such as trophies).
        if (Environment.GetEnvironmentVariable("MODAC2_DIAG_RECIPES") == "1")
            foreach (var r in result.Recipes.Values.OrderBy(r => r.Id))
                Log.Info($"Recipe {r.Id} {r.Name}: " + string.Join("; ", r.Ingredients.Select(i => i.Trait != 0 ? $"{i.Amount} {i.Description}"
                    : $"{i.Amount} of [{string.Join("/", i.Items.Select(id => item(id)?.Name ?? $"0x{id:X8}"))}]")) +
                    " -> " + string.Join(", ", r.Products.Select(p => $"{p.Quantity} {item(p.Entity)?.Name ?? $"0x{p.Entity:X8}"}")));
        foreach (var (reason, recipes) in withheld.OrderByDescending(p => p.Value.Count))
            Log.Info($"Crafting: {recipes.Count} recipe(s) withheld: {reason} ({string.Join(", ", recipes.Take(4))}{(recipes.Count > 4 ? ", ..." : "")}).");
        Log.Info($"Crafting: 2002 mutations on {result.Recipes.Values.Count(r => r.MutationFamilies.Length > 0)} recipes " +
            $"({string.Join(", ", result.Recipes.Values.SelectMany(r => r.MutationFamilies).GroupBy(f => f).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}); " +
            $"superior bonuses on {result.Recipes.Values.Count(r => r.SuperiorEffects.Length > 0)}.");
        Log.Info($"Crafting: {result.Recovered} installed recipe graphs recovered; {result.Recipes.Count} recipes supported in {result.Recipes.Values.Select(r => r.Subject).Distinct().Count()} subjects; " +
            $"{result.Materials.Count} native materials; {result.InitiallyLocked.Count} recipes unlock through mastery. Kingsland's rules: " +
            $"{(GameServer.SteadyCrafting ? "no failure or mutation rolls (MODAC2_STEADY_CRAFT, for the replays)" : "failure rolls")}, mastery after {MasteryCount} successes.");
        if (legions) NativeCraft.Load(result, portal, resolve, item);
        return result;
    }

    /// <summary>Reserve all inputs before any mutation; several requirements cannot spend the same unit twice.</summary>
    public static Dictionary<ulong, uint>? Plan(SavedCharacter who, CraftRecipe recipe, out string missing,
        IReadOnlyDictionary<uint, ulong>? slots = null, ulong retained = 0)
    {
        var used = new Dictionary<ulong, uint>();
        var ordinals = recipe.SlotOrdinals;
        for (var index = 0; index < recipe.Ingredients.Length; index++)
        {
            if (index == 0 && retained != 0) continue;
            var requirement = recipe.Ingredients[index];
            var remaining = requirement.Amount;
            var selected = slots?.GetValueOrDefault(ordinals[index]);
            foreach (var item in who.Items.Where(i => i.Id != retained && (selected is null || selected == i.Id) && requirement.Accepts(i)))
            {
                var available = item.Quantity - Math.Min(item.Quantity, used.GetValueOrDefault(item.Id));
                var rating = requirement.Rating(item);
                var take = Math.Min(available, (remaining + rating - 1) / rating);
                if (take == 0) continue;
                used[item.Id] = used.GetValueOrDefault(item.Id) + take;
                remaining -= Math.Min(remaining, take * rating);
                if (remaining == 0) break;
            }
            if (remaining > 0) { missing = $"{remaining} more {requirement.Description}"; return null; }
        }
        // A tool the outcome leaves (CraftIngredient.Kept) must be there, but is not used up: its share leaves the plan.
        foreach (var (requirement, index) in recipe.Ingredients.Select((r, i) => (r, i)).Where(p => p.r.Kept))
            foreach (var item in who.Items.Where(i => used.ContainsKey(i.Id) && requirement.Accepts(i) &&
                         (slots?.GetValueOrDefault(ordinals[index]) is not { } chosen || chosen == i.Id)).ToList())
                used.Remove(item.Id);
        missing = "";
        return used;
    }

    /// <summary>
    /// The game's table of craft traits (record 0x7000039E, beside the vocations' 0x7000039F): each trait's own record names the
    /// material that carries it (<c>[trait, name, description, entity, 0]</c>). By material entity, the trait it gives. The Legions
    /// data's materials have no trait in their own qualities, so this table is what makes Iron iron.
    /// </summary>
    internal static Dictionary<uint, uint> ReadTraits(DatReader portal)
    {
        const uint master = 0x7000039E;
        var traits = new Dictionary<uint, uint>();
        if (!portal.contains(new DataId(master)) || WState.Read(portal.readFileBytes(new DataId(master))) is not { Count: > 1 } list)
            return traits;
        var entries = list.ToDictionary(n => n.Id);
        var hash = list[0].Fields.Take(3).Select(f => entries.GetValueOrDefault(f)?.Hash).FirstOrDefault(h => h is { Count: > 0 });
        foreach (var (trait, member) in hash ?? [])
        {
            var reference = entries.GetValueOrDefault(member);
            if (trait >> 28 is not (1 or 5) || reference is not { IsReference: true } || !portal.contains(new DataId(reference.Extra)) ||
                WState.Read(portal.readFileBytes(new DataId(reference.Extra))) is not { Count: > 0 } described ||
                described[0].Fields is not { Length: 5 } words || words[0] != trait || words[3] >> 24 != 0x47) continue;
            traits.TryAdd(words[3], trait);
        }
        return traits;
    }

    /// <summary>
    /// The Legions data's recipes. Their script classes have no names (the 2002 game's were Rcp_...), so each is recognised by its
    /// shape: a record of an unnamed class whose first member has 28 to 34 words (Recipe, and the mining, purifying, distilling and
    /// wagering recipes that add to it), with its craft checks, ingredient list, title and description where a recipe keeps them, and
    /// at least one craft check among its members. Each is given the class name the 2002 game would have had, from its title and its
    /// kind, so the rest of the loader reads both games' recipes the same way.
    /// </summary>
    private static IEnumerable<(string Name, uint Record, List<WStateMember>? Members)> LegionsRecipes(DatReader portal,
        Dictionary<uint, string> byPackage, Func<StringInfo?, string> resolve)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in portal.dids.Where(d => d.id >> 24 == 0x70 && !byPackage.ContainsKey(d.id & 0xFFFFFF)).Select(d => d.id).Order())
        {
            if (WState.Read(portal.readFileBytes(new DataId(record))) is not { Count: > 0 } members) continue;
            var root = members[0].Fields;
            if (root.Length is < 28 or > 34 || members[0].Package != (record & 0xFFFF) || !members.Any(m => m.Package == 0x1D0)) continue;
            var nodes = members.ToDictionary(m => m.Id);
            if (nodes.GetValueOrDefault(root[3])?.Hash is null || nodes.GetValueOrDefault(root[4])?.Native is null ||
                nodes.GetValueOrDefault(root[5])?.Text is not { } titleText || nodes.GetValueOrDefault(root[6])?.Text is null) continue;
            var title = resolve(titleText);
            var word = new string(title.Where(char.IsLetterOrDigit).ToArray());
            var name = root.Length switch
            {
                34 => "Rcp_Mine" + word,
                33 => "Rcp_" + word + "Purification",
                31 => "Rcp_" + word + "Distillation",
                30 => "Rcp_FickleFate" + word,
                _ when root[0] == 318 => "Rcp_TestMineExtract",
                _ when title.StartsWith("Dye ", StringComparison.Ordinal) => "Rcp_Dye" + word[3..],
                _ when title.StartsWith("Enhance ", StringComparison.Ordinal) => "Rcp_Enhance" + word[7..],
                _ when title.StartsWith("Improve ", StringComparison.Ordinal) => "Rcp_Boost" + word[7..],
                _ when root[18] == 12 => "Rcp_Quest" + word,
                _ => "Rcp_" + word,
            };
            // Two recipes can share a title (one for each species' armour); the recipe's own number keeps their class names apart.
            if (!seen.Add(name)) seen.Add(name += "_" + root[0]);
            yield return (name, record, members);
        }
    }

    private static Dictionary<uint, string> ReadSubjects(DatReader portal, Func<StringInfo?, string> resolve)
    {
        const uint master = 0x7000039F;
        var names = new Dictionary<uint, string>();
        if (!portal.contains(new DataId(master)) || WState.Read(portal.readFileBytes(new DataId(master))) is not { Count: > 1 } list)
            return names;
        var entries = list.ToDictionary(n => n.Id);
        // The list's table of vocations is its second word in the 2002 data and its third in the Legions data (an icon comes first).
        var table = list[0].Fields.Take(3).Select(f => entries.GetValueOrDefault(f)?.Hash).FirstOrDefault(h => h is { Count: > 0 });
        foreach (var (id, member) in table ?? [])
        {
            var reference = entries.GetValueOrDefault(member);
            if (reference is not { IsReference: true } || !portal.contains(new DataId(reference.Extra)) ||
                WState.Read(portal.readFileBytes(new DataId(reference.Extra))) is not { Count: > 0 } vocation ||
                vocation[0].Fields.Length < 4) continue;
            names[id] = resolve(WState.Find(vocation, vocation[0].Fields[3])?.Text);
        }
        return names;
    }
}
