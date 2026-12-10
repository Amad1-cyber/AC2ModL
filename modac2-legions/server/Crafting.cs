// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed record CraftIngredient(uint Trait, uint Amount, uint[] Items, string Description)
{
    internal uint Ordinal { get; init; }
    internal uint EquipmentClass { get; init; }
    internal bool Accepts(SavedItem item) => item.Equipped == 0 && item.Quest == 0 && item.Quantity > 0 &&
        !GameServer.IsManual(item) && (Trait != 0 ? item.CraftTrait == Trait && item.CraftTraitAmount > 0 :
            Items.Contains(item.Entity) || EquipmentClass != 0 && GameServer.FitsCraftClass(item, EquipmentClass));

    internal uint Rating(SavedItem item) => Trait == 0 ? 1 : item.MaterialRating;
}
internal sealed record CraftProduct(uint Entity, uint Quantity);
internal sealed record CraftRecipe(uint Id, string Class, string Name, string Description, uint Level, uint Gold,
    CraftIngredient[] Ingredients, CraftProduct[] Products, uint[] Unlocks, int Quality)
{
    internal string Subject { get; init; } = "";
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
    public HashSet<uint> InitiallyLocked { get; } = new();
    public int Recovered { get; private set; }
    public const uint MasteryCount = 5, MaximumStack = 10000, MaximumPurchase = 500;

    public bool Unlocked(SavedCharacter who, CraftRecipe recipe) => !InitiallyLocked.Contains(recipe.Id) || who.KnownRecipes.Contains(recipe.Id);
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
        // Why a recipe is withheld, counted for the start-up log (1 December 2026, your "restore the crafts for all specifications").
        var withheld = new Dictionary<string, List<string>>(); var diagCount = new Dictionary<string, int>();
        void Withhold(string why, string recipe) { if (!withheld.TryGetValue(why, out var list)) withheld[why] = list = new(); list.Add(recipe); }
        foreach (var (name, package) in names.Where(p => p.Key.StartsWith("Rcp_", StringComparison.Ordinal)))
        {
            var did = new DataId(0x70000000u | (uint)package);
            if (!portal.contains(did) || WState.Read(portal.readFileBytes(did)) is not { Count: > 0 } members) continue;
            result.Recovered++;
            var nodes = members.ToDictionary(m => m.Id);
            var root = members[0].Fields;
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
                if (effect is { IsReference: true } && byPackage.GetValueOrDefault(effect.Extra & 0xFFFF, "").Contains("GrantRecipe") &&
                    float.IsFinite(value) && value is >= 1 and <= 10000 && value == MathF.Truncate(value)) unlocks.Add((uint)value);
            }
            var title = resolve(nodes.GetValueOrDefault(root[4])?.Text);
            if (title.Length == 0) { Withhold("no title", name); continue; }
            var operation = CraftOperation.Read(portal, kind, root, outcomes, nodes);
            if (operation is null) { Withhold("unrecognized recipe action", name); continue; }
            // The retail mutation (0.5.3): the ordinary outcome's (the check's 1.0) MutateRecipeAction and BiasProfile, and the superior
            // outcome's (the highest check below 2.0, 1.95 in the data) crafted bonuses.
            var families = new List<PropertyFamily>(); var quality = 0u; var superior = new List<CraftItemEffect>();
            if (kind == CraftKind.Create)
            {
                var levels = checkHash.Select(p => (Key: BitConverter.UInt32BitsToSingle(p.Key), p.Value)).ToArray();
                var ordinary = levels.Where(c => c.Key == 1f).SelectMany(c => OutcomesAt(c.Value)).SelectMany(a => a).ToArray();
                foreach (var mutate in ordinary.Where(a => a is { Package: 0x142, Fields.Length: 3 }))
                    if (nodes.GetValueOrDefault(mutate.Fields[2]) is { Package: 0x237, Fields.Length: 4 } bias &&
                        nodes.GetValueOrDefault(bias.Fields[2])?.Hash is { Count: > 0 } biased && bias.Fields[3] is > 0 and <= 1000)
                    {
                        quality = Math.Max(quality, bias.Fields[3]);
                        foreach (var key in biased.Keys)
                            if (RetailItemProperties.FamilyOfMutation(key) is { } family && !families.Contains(family)) families.Add(family);
                    }
                var better = levels.Where(c => c.Key is > 1f and < 2f).OrderByDescending(c => c.Key).Take(1)
                    .SelectMany(c => OutcomesAt(c.Value)).SelectMany(a => a);
                foreach (var applied in better.Where(a => a is { Package: 0x141, Fields.Length: 5 }))
                {
                    var reference = nodes.GetValueOrDefault(applied.Fields[3]);
                    if (reference is not { IsReference: true } || !byPackage.GetValueOrDefault(reference.Extra & 0xFFFF, "").StartsWith("Eff_Crafted", StringComparison.Ordinal) ||
                        !portal.contains(new DataId(reference.Extra)) || WState.Read(portal.readFileBytes(new DataId(reference.Extra))) is not { Count: > 0 } effect ||
                        effect[0].Fields.Length < 30) continue;
                    var stat = effect.FirstOrDefault(n => n.Id == effect[0].Fields[29])?.Native?.ElementAtOrDefault(1) ?? 0;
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
        missing = "";
        return used;
    }

    private static Dictionary<uint, string> ReadSubjects(DatReader portal, Func<StringInfo?, string> resolve)
    {
        const uint master = 0x7000039F;
        var names = new Dictionary<uint, string>();
        if (!portal.contains(new DataId(master)) || WState.Read(portal.readFileBytes(new DataId(master))) is not { Count: > 1 } list)
            return names;
        var entries = list.ToDictionary(n => n.Id);
        foreach (var (id, member) in WState.HashAt(list, list[0].Fields[1]))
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
