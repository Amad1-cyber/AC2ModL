// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// One of the game's craft skills (CraftSkill, 12 words in the 7160 data: 1 its cap, 2 its name, 5 its AdvancementTable, 7 its daily
/// LevelMappingTable, 8 m_fGenericXPMod, 9 m_bCannotRaise, 11 its default-experience LevelMappingTable).
/// </summary>
internal sealed record NativeCraftSkill(uint Id, string Name, string Vocation, uint Cap)
{
    /// <summary>The craft experience a skill holds in all at each level (its AdvancementTable, index = level; levels 0 and 1 cost nothing).</summary>
    public ulong[] Advancement { get; init; } = [];
    /// <summary>By level, from 1: how much a day teaches at the full rate (the daily table).</summary>
    public ulong[] Daily { get; init; } = [];
    /// <summary>By level, from 1: what a craft of that level teaches when its recipe names no amount (the default table).</summary>
    public ulong[] DefaultExperience { get; init; } = [];
    /// <summary>The game's m_bCannotRaise: the Craft tab's raise does not spend the free pool on this skill (practice still raises it).</summary>
    public bool CannotRaise { get; init; }

    /// <summary>The highest level: the skill's cap, within its table (0 when the table was not read).</summary>
    public uint MaximumLevel => Advancement.Length < 2 ? 0 : Math.Min(Cap, (uint)Advancement.Length - 1);
    /// <summary>What the next level costs from <paramref name="level"/>; 0 at the highest level.</summary>
    public ulong Cost(uint level) => level >= MaximumLevel ? 0 : Advancement[level + 1] - Advancement[level];
    public ulong DailyAt(uint level) => At(Daily, level);
    public ulong DefaultAt(uint level) => At(DefaultExperience, level);
    private static ulong At(ulong[] table, uint level) => table.Length == 0 ? 0 : table[Math.Clamp((int)level, 1, table.Length) - 1];
}

/// <summary>
/// Newer clients address crafting skills and recipes by installed data ID. Build 227 (10 December 2026, your "no addition of the skill
/// works; it all lists 0"): the craft skills learn and are raised as in the game's Craft 2.0, from its own tables. Each use of a skill
/// teaches craft experience (a recipe's own amount, or its skill's default table at the recipe's level; half on a failure; gathering
/// teaches as a level-1 craft), at the skill's learning rate: full until it has learnt its level's daily amount since the day started
/// over (22 hours after the first lesson), then 75%, 50% after twice that and 25% after three times. Four fifths go toward the skill's next
/// level, which rises by itself when that is paid; one fifth goes into the free pool (AvailableCraftXP), which the Craft tab's raise spends
/// on any skill's next level. Level 1 costs nothing, so the first raise or lesson of a skill makes it level 1.
/// </summary>
internal static class NativeCraft
{
    private const ushort CraftSkillPackage = 0x33AF, RecipePackage = 0x1D7;
    private const uint RecipeRecordPackage = 0x1D9, CraftSkillRecordPackage = 0x345F;
    private const uint CraftRegistryPackage = 0x1D2;
    /// <summary>The 7160 data's AdvancementTable and LevelMappingTable script classes (AC2RE's 485 and 7054).</summary>
    private const ushort AdvancementTablePackage = 0x1E5, LevelMappingTablePackage = 0x331F;
    private const int TableWords = 1 + 2 * 1024;
    internal static readonly TimeSpan LearningDay = TimeSpan.FromHours(22);

    internal static void Load(CraftCatalog catalog, DatReader portal, Func<StringInfo?, string> resolve, Func<uint, SavedItem?> item)
    {
        var nativeRecipes = new List<(uint Id, List<WStateMember> Graph)>();
        foreach (var id in portal.dids.Where(id => id.id >> 24 == 0x6F))
        {
            var bytes = portal.readFileBytes(id);
            var package = RootPackage(bytes);
            if (package is not (CraftSkillPackage or RecipePackage or 0x368A or 0x368B or
                >= 0x36A4 and <= 0x36A9 or 0x3738 or 0x37D7 or >= 0x38CA and <= 0x38CE) ||
                WState.Read(bytes, TableWords) is not { Count: > 0 } graph) continue;
            var fields = graph[0].Fields;
            if (package == CraftSkillPackage && fields.Length == 12)
            {
                var name = resolve(WState.Find(graph, fields[2])?.Text);
                if (name.Length != 0)
                    catalog.NativeSkills.TryAdd(id.id, new(id.id, name, Vocation(name), fields[1])
                    {
                        Advancement = Advancement(portal, fields[5]), Daily = LevelTable(portal, fields[7]),
                        DefaultExperience = LevelTable(portal, fields[11]), CannotRaise = fields[9] != 0,
                    });
            }
            else if (fields.Length is 37 or 40) nativeRecipes.Add((id.id, graph));
        }

        foreach (var (id, graph) in nativeRecipes)
            if (ReadRecipe(id, graph, catalog.NativeSkills, resolve, item, did => LevelTableFrom(portal, did)) is { } recipe)
                catalog.Recipes.TryAdd(id, recipe);
        var loaded = catalog.Recipes.Values.Where(r => r.CraftSkillId != 0).ToArray();
        Log.Info($"Crafting: {catalog.NativeSkills.Count} craft skills and {loaded.Length} data-ID recipes loaded ({loaded.Count(r => r.UnavailableReason is null)} executable).");
        // The Craft tab lists them all; why the rest are listed but not made here, largest first (the next ones to support).
        foreach (var why in loaded.Where(r => r.UnavailableReason is not null).GroupBy(r => r.UnavailableReason!).OrderByDescending(g => g.Count()))
            Log.Info($"Crafting: {why.Count()} data-ID recipes listed but not made here: {why.Key} " +
                     $"({string.Join(", ", why.Take(4).Select(r => r.Name))}{(why.Count() > 4 ? ", ..." : "")}; " +
                     $"{string.Join(", ", why.GroupBy(r => r.Subject).OrderByDescending(g => g.Count()).Take(4).Select(g => $"{g.Key} {g.Count()}"))}).");
        foreach (var s in catalog.NativeSkills.Values.OrderBy(s => s.Name))
            Log.Trace($"Craft skill {s.Name}: next level from 0/1/10/50/149 costs {string.Join("/", new uint[] { 0, 1, 10, 50, 149 }.Select(l => s.Cost(l)))}; " +
                $"default at 1/10/50/150 {string.Join("/", new uint[] { 1, 10, 50, 150 }.Select(s.DefaultAt))}; daily at 1/10/50/150 {string.Join("/", new uint[] { 1, 10, 50, 150 }.Select(s.DailyAt))}.");
        Log.Info("Craft skills: " + string.Join("; ", catalog.NativeSkills.Values.OrderBy(s => s.Name).Select(s =>
            $"{s.Name} 0x{s.Id:X8} to {s.MaximumLevel} ({(s.Advancement.Length > 0 ? s.Advancement[^1] : 0):#,0} in all{(s.CannotRaise ? ", not raised" : "")}" +
            $"{(s.Daily.Length == 0 ? ", no daily table" : "")}{(s.DefaultExperience.Length == 0 ? ", no default table" : "")})")) + ".");
    }

    /// <summary>A skill's AdvancementTable: the experience held in all at each level; empty unless complete and never decreasing from 0, 0.</summary>
    private static ulong[] Advancement(DatReader portal, uint did)
    {
        var table = Numbers(portal, did, AdvancementTablePackage, out _);
        if (table.Length < 2 || table[0] != 0 || table[1] != 0) return [];
        for (var level = 1; level < table.Length; level++) if (table[level] < table[level - 1]) return [];
        return table;
    }

    /// <summary>A LevelMappingTable laid out by level from 1 (m_bNonContiguous 0, m_minLevel 1); empty otherwise.</summary>
    private static ulong[] LevelTable(DatReader portal, uint did)
    {
        var table = Numbers(portal, did, LevelMappingTablePackage, out var fields);
        return fields is [0, _, _, _, 1] ? table : [];
    }

    /// <summary>The 64-bit numbers of a table record's native array (<c>[n][lo hi]...</c>), and the record's own words.</summary>
    private static ulong[] Numbers(DatReader portal, uint did, ushort package, out uint[] fields)
    {
        fields = [];
        var id = new DataId(did);
        if (did >> 24 != 0x6F || !portal.contains(id) || WState.Read(portal.readFileBytes(id), TableWords) is not { Count: > 1 } graph ||
            graph[0].Package != package) return [];
        fields = graph[0].Fields;
        var raw = graph.Skip(1).Select(m => m.Native).FirstOrDefault(n => n is { Length: >= 3 } && n[0] is > 0 and <= 1024 && n.Length == 1 + 2 * (int)n[0]);
        if (raw is null) return [];
        var table = new ulong[raw[0]];
        for (var i = 0; i < table.Length; i++) table[i] = raw[1 + 2 * i] | (ulong)raw[2 + 2 * i] << 32;
        return table;
    }

    private static ushort RootPackage(byte[] bytes)
    {
        if (bytes.Length < 28) return 0;
        var count = BitConverter.ToUInt32(bytes, 8);
        if (count == 0 || count > (bytes.Length - 24) / 4) return 0;
        return (ushort)(BitConverter.ToUInt32(bytes, 20 + (int)count * 4) >> 16);
    }

    private static string Vocation(string name)
    {
        if (name.StartsWith("Armor:", StringComparison.OrdinalIgnoreCase)) return "Armorcraft";
        if (name.StartsWith("Weapons:", StringComparison.OrdinalIgnoreCase)) return "Weaponcraft";
        if (name.StartsWith("Mining:", StringComparison.OrdinalIgnoreCase)) return "Mining";
        return name.Equals("Tools", StringComparison.OrdinalIgnoreCase) ? "Toolmaking" : name;
    }

    private static CraftRecipe? ReadRecipe(uint id, List<WStateMember> graph, Dictionary<uint, NativeCraftSkill> skills,
        Func<StringInfo?, string> resolve, Func<uint, SavedItem?> item, Func<uint, (ulong[] Table, uint From)> tableOf)
    {
        var fields = graph[0].Fields;
        var flags = (Recipe.Flag)fields[20];
        if (!skills.TryGetValue(fields[11], out var skill) || fields[15] == 0) return null;

        var nodes = graph.ToDictionary(n => n.Id);
        var name = resolve(nodes.GetValueOrDefault(fields[8])?.Text);
        if (name.Length == 0) return null;
        var ingredients = ReadIngredients(nodes, fields[7], resolve, item, tableOf, out var spinnerMin, out var spinnerMax, out var whyIngredients);
        var whyProducts = "";
        var outcome = ingredients is null ? null : ReadProducts(nodes, fields[5], ingredients, item, out whyProducts);
        var products = outcome?.Products;
        // A tool the outcome leaves in the backpack: needed, not used up (CraftIngredient.Kept).
        if (outcome is { Kept.Count: > 0 } && ingredients is not null)
            ingredients = ingredients.Select(i => outcome.Value.Kept.Contains(i.Ordinal) ? i with { Kept = true } : i).ToArray();

        var minimumLevel = flags.HasFlag(Recipe.Flag.HasMinLevelRestriction) ? Math.Max(1, fields[22]) : 1;
        var maximumLevel = flags.HasFlag(Recipe.Flag.HasMaxLevelRestriction) ? fields[10] : uint.MaxValue;
        string? unavailable = null;
        if (minimumLevel > maximumLevel) unavailable = "recipe level range is invalid";
        else if (fields[28] != 0) unavailable = "requires a recipe-specific target";
        // HasRequiredEffect: in the retail game the crafter first learnt the recipe from its scroll (an effect on the character). In this
        // Legions world every recipe is known from the start (CraftCatalog.AllRecipesKnown), so the learning is taken as done
        // (10 December 2026, your "it should have all the recipes in the craft list ... for it to work in the crafts section of the UI").
        else if ((flags & (Recipe.Flag.IsDynamicCost | Recipe.Flag.IsChargeRefreshing)) != 0 || fields[34] > 1_000_000)
            unavailable = "uses a cost or charge rule this world does not execute";
        else if (ingredients is null || products is null)
            unavailable = $"uses ingredients or outcomes this world does not execute ({(ingredients is null ? whyIngredients : whyProducts)})";
        // Its craft experience (Recipe words 24 and 27, as AC2RE lays the 37 words out): a fixed amount, or its own table by level.
        var (table, from) = flags.HasFlag(Recipe.Flag.IsDynamicCraftXP) ? InlineLevelTable(nodes, fields[24]) : ([], 1u);
        var recipe = new CraftRecipe(id, "", name, resolve(nodes.GetValueOrDefault(fields[9])?.Text), minimumLevel,
            flags.HasFlag(Recipe.Flag.IsFixedCost) ? fields[34] : 0, ingredients ?? [], products ?? [], [], 0)
        {
            Subject = skill.Name, CraftSkillId = skill.Id, CraftVocation = skill.Vocation, UseLimit = fields[15],
            Operation = new(skill.Name == "Quest Recipes" ? CraftKind.Quest : CraftKind.Create) { MaximumLevel = maximumLevel },
            UnavailableReason = unavailable,
            CraftExperience = flags.HasFlag(Recipe.Flag.IsFixedCraftXP) ? fields[27] : 0,
            CraftExperienceTable = table, CraftExperienceFrom = from,
            SpinnerMin = spinnerMin, SpinnerMax = spinnerMax,
            ProductChoices = outcome?.Choices ?? [],
        };
        Log.Trace($"Craft recipe 0x{id:X8} {name}: {skill.Name}, level {minimumLevel}, flags 0x{fields[20]:X}, craft experience " +
            $"{RecipeExperience(skill, recipe, false)} (fixed {recipe.CraftExperience}, own table {table.Length} from {from}, default {skill.DefaultAt(minimumLevel)}).");
        return recipe;
    }

    /// <summary>A LevelMappingTable held in the recipe's own graph (contiguous): its numbers and the level the first is for.</summary>
    private static (ulong[] Table, uint From) InlineLevelTable(Dictionary<uint, WStateMember> nodes, uint reference)
    {
        if (nodes.GetValueOrDefault(reference) is not { Package: LevelMappingTablePackage, Fields: [0, _, var map, _, var from] } ||
            nodes.GetValueOrDefault(map)?.Native is not { Length: >= 3 } raw || raw[0] is 0 or > 1024 || raw.Length != 1 + 2 * (int)raw[0]) return ([], 1);
        var table = new ulong[raw[0]];
        for (var i = 0; i < table.Length; i++) table[i] = raw[1 + 2 * i] | (ulong)raw[2 + 2 * i] << 32;
        return (table, Math.Max(1, from));
    }

    /// <summary>
    /// The Ingredient flags read here: a fixed or dynamic stack size, a spinner range, a forced description, and the item level and
    /// arcane lore an ingredient asks for (AC2RE Ingredient.Flag 1 to 0x80; the level and lore asked for are not checked here).
    /// </summary>
    private const uint KnownIngredientFlags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x20 | 0x40 | 0x80;
    /// <summary>The item classes an ingredient may name instead of items (CraftIngredient.EquipmentClass, as the 2002 reader takes them).</summary>
    private static readonly uint[] IngredientClasses = [0xE3E, 0xFEF, 0x1049];

    /// <summary>
    /// A Legions recipe's ingredients. A fixed amount, or (10 December 2026, your "restore all of it": the weapons, armour and tools of
    /// the Craft tab) a dynamic one: the amount by the level chosen with the spinner, from the ingredient's stack table. An ingredient
    /// no level needs (its table all 0) is left out. Null when one cannot be supplied here.
    /// </summary>
    private static CraftIngredient[]? ReadIngredients(Dictionary<uint, WStateMember> nodes, uint list, Func<StringInfo?, string> resolve,
        Func<uint, SavedItem?> item, Func<uint, (ulong[] Table, uint From)> tableOf, out uint spinnerMin, out uint spinnerMax, out string why)
    {
        spinnerMin = spinnerMax = 0;
        why = "";
        var slots = new List<CraftIngredient>();
        foreach (var index in Members(nodes, list))
        {
            if (nodes.GetValueOrDefault(index) is not { Package: 0x1D4, Fields.Length: 19 } ingredient) { why = "an ingredient of another layout"; return null; }
            var f = ingredient.Fields;
            var flags = f[7];
            if (f[0] == 0 || slots.Any(slot => slot.Ordinal == f[0])) { why = "an ingredient without its own slot"; return null; }
            // f[5] and f[14], the item flags an ingredient requires or refuses (attuned, bonded...), are not checked here.
            if ((flags & ~KnownIngredientFlags) != 0 || (flags & 3) == 0) { why = $"an ingredient with flags 0x{flags:X}"; return null; }
            var dynamic = (flags & 2) != 0;
            var (table, from) = dynamic ? tableOf(Reference(nodes, f[18])) : ([], 1u);
            if (dynamic && table.Length == 0) { why = "a dynamic ingredient whose stack table cannot be read"; return null; }
            if (dynamic && table.All(v => v == 0)) continue;
            if (!dynamic && f[12] is 0 or > CraftCatalog.MaximumStack) { why = $"an ingredient amount of {f[12]}"; return null; }
            var allowed = nodes.GetValueOrDefault(f[6])?.Hash?.Keys.Where(id => item(id) is not null).ToArray() ?? [];
            var classes = nodes.GetValueOrDefault(f[13])?.Hash?.Keys.ToArray() ?? [];
            var known = allowed.Length == 0 ? classes.Where(IngredientClasses.Contains).ToArray() : [];
            var equipmentClass = known.FirstOrDefault();
            if (allowed.Length == 0 && equipmentClass == 0)
            { why = classes.Length > 0 ? $"an ingredient of item class {string.Join("/", classes.Select(c => "0x" + c.ToString("X")))}" : "an ingredient naming no item this world has"; return null; }
            if ((flags & 4) != 0 && f[10] >= f[4])
            {
                spinnerMin = spinnerMin == 0 ? f[4] : Math.Min(spinnerMin, f[4]);
                spinnerMax = Math.Max(spinnerMax, f[10]);
            }
            var description = resolve(nodes.GetValueOrDefault(f[1])?.Text);
            var amount = dynamic ? (uint)Math.Min(CraftCatalog.MaximumStack, table.First(v => v > 0)) : f[12];
            slots.Add(new(0, amount, allowed, description.Length > 0 ? description : allowed.Length > 0 ? item(allowed[0])!.Name : "an item of its kind")
                { Ordinal = f[0], EquipmentClass = equipmentClass, OtherClasses = known.Skip(1).ToArray(), AmountByLevel = table, AmountFrom = from });
        }
        return slots.ToArray();
    }

    /// <summary>The data ID a graph node refers to (0 when it is not a reference).</summary>
    private static uint Reference(Dictionary<uint, WStateMember> nodes, uint id) => nodes.GetValueOrDefault(id) is { IsReference: true } node ? node.Extra : 0;

    /// <summary>
    /// The recipe actions a Legions outcome may hold: AC2RE's Animation, AppearanceMod, CustomFailure, CustomSuccess, Destroy, Flag,
    /// ItemEffect, Mutate, PlayerEffect, Produce, Stamp and Text (packages 314 to 327), and the 7160 data's attune and bind actions
    /// (0x3D31 and 0x3D32: ordinal, spinner minimum and maximum). What this world makes of them: the products and what is used up;
    /// the mutations, effects and stamps are not applied yet (the item comes with its own properties).
    /// </summary>
    private static readonly HashSet<ushort> RecipeActions = [0x13A, 0x13B, 0x13C, 0x13E, 0x13F, 0x140, 0x141, 0x142, 0x143, 0x144, 0x146, 0x147, 0x20D7, 0x3D31, 0x3D32];

    /// <summary>
    /// What a Legions recipe makes: its ordinary success, the lowest outcome check (from 1.0) whose outcomes make something; this world
    /// rolls failure its own way, so the failure, superior and critical branches are not read. One product, or (the Practice recipes)
    /// a weighted table of products to draw from; and the ingredients that outcome leaves in the backpack (no DestroyRecipeAction for
    /// their slot: tools). Null when it makes nothing this world can make.
    /// </summary>
    private static (CraftProduct[] Products, (CraftProduct[] Products, float Weight)[] Choices, HashSet<uint> Kept)? ReadProducts(
        Dictionary<uint, WStateMember> nodes, uint reference, CraftIngredient[] ingredients, Func<uint, SavedItem?> item, out string why)
    {
        why = "";
        if (nodes.GetValueOrDefault(reference)?.Hash is not { Count: > 0 } checks) { why = "no outcomes"; return null; }
        foreach (var (_, check) in checks.Select(p => (Key: BitConverter.UInt32BitsToSingle(p.Key), p.Value))
                     .Where(p => p.Key >= 1f).OrderBy(p => p.Key))
        {
            if (nodes.GetValueOrDefault(check) is not { Package: 0x1D0, Fields.Length: 3 } branch ||
                nodes.GetValueOrDefault(branch.Fields[2])?.Hash is not { Count: > 0 } outcomes) { why = "an outcome check of another layout"; return null; }
            var choices = new List<(CraftProduct[] Products, float Weight)>();
            HashSet<uint>? kept = null;
            foreach (var outcome in outcomes.Values)
            {
                if (nodes.GetValueOrDefault(outcome) is not { Package: 0x1D1, Fields.Length: 4 } result) { why = "an outcome of another layout"; return null; }
                var actions = Members(nodes, result.Fields[0]).Select(id => nodes.GetValueOrDefault(id)).OfType<WStateMember>().ToArray();
                if (actions.FirstOrDefault(a => !RecipeActions.Contains(a.Package)) is { } unknown) { why = $"an outcome action 0x{unknown.Package:X}"; return null; }
                var made = actions.Where(a => a is { Package: 0x144, Fields.Length: 5 } && (a.Fields[1] & 3) != 0)
                    .Select(a => new CraftProduct(a.Fields[2], Math.Max(1, a.Fields[4]))).ToArray();
                if (made.Length == 0) continue; // this outcome makes nothing (a failure among them)
                if (made.FirstOrDefault(p => item(p.Entity) is null) is { } missing) { why = $"a product (0x{missing.Entity:X8}) this world does not have"; return null; }
                if (made.Any(p => p.Quantity > 10)) { why = "more than ten of a product"; return null; }
                var destroyed = actions.Where(a => a is { Package: 0x13F, Fields.Length: 6 }).Select(a => a.Fields[0]).ToHashSet();
                kept ??= ingredients.Where(i => !destroyed.Contains(i.Ordinal)).Select(i => i.Ordinal).ToHashSet();
                var weight = BitConverter.UInt32BitsToSingle(result.Fields[2]);
                choices.Add((made, float.IsFinite(weight) && weight > 0 ? weight : 1));
            }
            if (choices.Count == 0) continue;
            var one = choices.All(c => c.Products.SequenceEqual(choices[0].Products));
            return (choices[0].Products, one ? [] : choices.ToArray(), kept ?? []);
        }
        why = "no product";
        return null;
    }
    /// <summary>A LevelMappingTable by data ID (contiguous or not, as the 7160 stack tables are): its numbers, and the level the first is for.</summary>
    private static (ulong[] Table, uint From) LevelTableFrom(DatReader portal, uint did)
    {
        var table = Numbers(portal, did, LevelMappingTablePackage, out var fields);
        return table.Length == 0 || fields.Length < 5 ? ([], 1u) : (table, Math.Max(1, fields[4]));
    }

    private static IEnumerable<uint> Members(Dictionary<uint, WStateMember> nodes, uint reference) =>
        nodes.GetValueOrDefault(reference)?.Native is { Length: > 0 } list && list[0] == list.Length - 1 ? list.Skip(1) : [];

    internal static RawMessage Registry(CraftCatalog catalog, SavedCharacter character)
    {
        var skills = catalog.NativeSkills.Values.OrderBy(skill => skill.Id).ToArray();
        var recipes = catalog.Recipes.Values.Where(recipe => recipe.CraftSkillId != 0 && catalog.Unlocked(character, recipe))
            .OrderBy(recipe => recipe.Id).ToArray();
        var records = new List<Script2002.Heap>
        {
            // m_usageResetTime 0.0 is tagged 0x83/0xCD, as in the 7160 library's own default CraftRegistry (0x700001D2); Real() tags 0xC3.
            Script2002.Object(CraftRegistryPackage, [Script2002.Ref(Script2002.Null), (0, 3), Script2002.Int(0), (0, 0x83), (0, 0xCD),
                Script2002.Ref(2), Script2002.Ref(3)]),
            Map(skills.Select(skill => skill.Id).ToArray(), 4),
            Map(recipes.Select(recipe => recipe.Id).ToArray(), (uint)(4 + skills.Length)),
        };
        foreach (var skill in skills)
            records.Add(SkillRecord(character, skill));
        foreach (var recipe in recipes)
            records.Add(Script2002.Object(RecipeRecordPackage, [Script2002.Int(0), .. Script2002.Real(-1),
                Script2002.Int(character.CraftProgress.GetValueOrDefault(recipe.Id)), .. Script2002.Real(-1),
                Script2002.Int(recipe.UseLimit == uint.MaxValue ? uint.MaxValue : recipe.UseLimit - Math.Min(recipe.UseLimit, character.CraftProgress.GetValueOrDefault(recipe.Id))),
                Script2002.Int(recipe.Id), .. Script2002.Real(-1), Script2002.Int(0), Script2002.Int(uint.MaxValue)]));

        return Script2002.Call((uint)ClientEventFunctionId.Craft__CraftRefresh,
            Script2002.Build(data => Script2002.Graph(data, records.ToArray())));
    }

    private static Script2002.Heap Map(uint[] keys, uint firstObject)
    {
        // In bucket order: sent in number order, the client kept only a few of the 866 recipes (Script2002.TableHeader).
        var words = new List<uint> { Script2002.TableHeader(keys.Length) };
        foreach (var i in Script2002.BucketOrder(keys)) { words.Add(keys[i]); words.Add(firstObject + (uint)i); }
        return Script2002.Native(0x11, words.ToArray());
    }

    /// <summary>A skill's CraftSkillRecord: today's experience, the skill, the experience toward its next level, and its level.</summary>
    private static Script2002.Heap SkillRecord(SavedCharacter character, NativeCraftSkill skill)
    {
        var state = character.CraftSkills.GetValueOrDefault(skill.Id);
        var today = state is null || DateTimeOffset.UtcNow >= character.CraftLearningResetAt ? 0 : state.EarnedToday;
        return Script2002.Object(CraftSkillRecordPackage, [.. Script2002.Long(today), Script2002.Int(skill.Id),
            .. Script2002.Long(state?.Experience ?? 0), Script2002.Int(state?.Level ?? 0)]);
    }

    /// <summary>Refreshes a skill in the 7160 Craft tab. Its 0x82060034 handler iterates an RList of craft skill records.</summary>
    internal static RawMessage SkillUpdate(SavedCharacter character, NativeCraftSkill skill) =>
        Script2002.Call((uint)ClientEventFunctionId.Craft__UpdateCraftSkill_Done,
            Script2002.Build(data => Script2002.Graph(data, Script2002.Native((uint)NativeType.RList, 1, 2), SkillRecord(character, skill))));

    /// <summary>What one lesson taught: in all, toward the skill, into the free pool, the levels it rose, and the learning rate (percent).</summary>
    internal sealed record Lesson(ulong Earned, ulong ToSkill, ulong ToPool, uint LevelsGained, int Percent);

    /// <summary>The skill's learning rate now: 100% until it has learnt its level's daily amount today, then 75%, 50% and 25%.</summary>
    internal static int LearningPercent(SavedCharacter who, NativeCraftSkill skill, DateTimeOffset now)
    {
        var state = who.CraftSkills.GetValueOrDefault(skill.Id);
        if (state is null || now >= who.CraftLearningResetAt) return 100;
        var daily = skill.DailyAt(Math.Max(1, state.Level));
        if (daily == 0) return 100;
        return state.EarnedToday < daily ? 100 : state.EarnedToday < 2 * daily ? 75 : state.EarnedToday < 3 * daily ? 50 : 25;
    }

    /// <summary>
    /// Teaches <paramref name="experience"/> craft experience by using <paramref name="skill"/>, at its learning rate: four fifths toward
    /// its next level (each level it pays for is gained at once; at the highest level that share goes to the pool too) and the rest into
    /// the free pool. Nothing when <paramref name="experience"/> is 0.
    /// </summary>
    internal static Lesson Learn(SavedCharacter who, NativeCraftSkill skill, ulong experience, DateTimeOffset now)
    {
        if (experience == 0) return new(0, 0, 0, 0, 100);
        experience = ServerRules.Current.ScaleCraftExperience(experience); // the world's craft experience rate (rules.json)
        if (now >= who.CraftLearningResetAt)
        {
            foreach (var other in who.CraftSkills.Values) other.EarnedToday = 0;
            who.CraftLearningResetAt = now + LearningDay;
        }
        var percent = LearningPercent(who, skill, now);
        if (!who.CraftSkills.TryGetValue(skill.Id, out var state)) who.CraftSkills[skill.Id] = state = new SavedCraftSkill();
        var earned = Math.Max(1, experience * (ulong)percent / 100);
        var toSkill = state.Level >= skill.MaximumLevel ? 0 : (earned * 4 + 2) / 5;
        var toPool = earned - toSkill;
        state.EarnedToday += earned;
        state.Experience += toSkill;
        who.TotalCraftExperience += earned;
        who.AvailableCraftExperience += toPool;
        var gained = 0u;
        while (state.Level < skill.MaximumLevel && state.Experience >= skill.Cost(state.Level))
        {
            state.Experience -= skill.Cost(state.Level);
            state.Level++; gained++;
        }
        if (state.Level >= skill.MaximumLevel && state.Experience > 0)
        {
            who.AvailableCraftExperience += state.Experience; // nothing is held toward a level past the highest
            state.Experience = 0;
        }
        return new(earned, toSkill, toPool, gained, percent);
    }

    /// <summary>
    /// The Craft tab's raise: the skill's next level, paid by what it already holds toward it, then the free craft pool, then the
    /// character's unspent skill experience. Every craft skill may be raised so, the practice-only ones too (10 December 2026, your
    /// "allow all skill exp spending"). Null when raised; otherwise why not (nothing changes).
    /// </summary>
    internal static string? Raise(SavedCharacter who, NativeCraftSkill skill) => Raise(who, skill, out _, out _);

    internal static string? Raise(SavedCharacter who, NativeCraftSkill skill, out ulong fromPool, out ulong fromSkillExperience)
    {
        fromPool = fromSkillExperience = 0;
        var state = who.CraftSkills.GetValueOrDefault(skill.Id) ?? new SavedCraftSkill();
        if (skill.MaximumLevel == 0) return $"{skill.Name} cannot be raised here: its advancement table could not be read.";
        if (state.Level >= skill.MaximumLevel) return $"{skill.Name} is already at its highest level, {skill.MaximumLevel}.";
        var cost = skill.Cost(state.Level);
        var owed = cost - Math.Min(cost, state.Experience);
        var pool = Math.Min(owed, who.AvailableCraftExperience);
        var rest = owed - pool;
        if (rest > who.AvailableExperience)
            return $"Raising {skill.Name} to level {state.Level + 1} takes {owed:#,0} experience: your free craft pool holds " +
                $"{who.AvailableCraftExperience:#,0} and your unspent skill experience {who.AvailableExperience:#,0}. Crafting, gathering and adventuring earn more.";
        who.AvailableCraftExperience -= pool;
        who.AvailableExperience -= rest;
        state.Experience -= cost - owed;
        state.Level++;
        who.CraftSkills[skill.Id] = state;
        (fromPool, fromSkillExperience) = (pool, rest);
        return null;
    }

    /// <summary>
    /// Every craft skill this world has, known (level 1 at least) so the Craft tab lists it and its recipes: the 7160 tab shows only
    /// the skills a character knows, and the step from 0 to 1 costs nothing in the game's own tables (10 December 2026, your "reveal the
    /// craft tab; show all recipes"). How many were learnt now.
    /// </summary>
    internal static int KnowAll(SavedCharacter who, CraftCatalog catalog)
    {
        var learnt = 0;
        foreach (var skill in catalog.NativeSkills.Values.Where(s => s.MaximumLevel >= 1))
        {
            var state = who.CraftSkills.GetValueOrDefault(skill.Id);
            if (state is { Level: >= 1 }) continue;
            state ??= new SavedCraftSkill();
            state.Level = 1;
            who.CraftSkills[skill.Id] = state;
            learnt++;
        }
        return learnt;
    }

    /// <summary>
    /// The craft experience a recipe of this skill teaches: its own amount, or the skill's default table at the recipe's level; half
    /// (at least 1) on a failure.
    /// </summary>
    internal static ulong RecipeExperience(NativeCraftSkill skill, CraftRecipe recipe, bool failed)
    {
        var level = Math.Max(1, recipe.Level);
        var own = recipe.CraftExperienceTable;
        var full = recipe.CraftExperience != 0 ? recipe.CraftExperience
            : own.Length > 0 ? own[Math.Clamp((int)level - (int)recipe.CraftExperienceFrom, 0, own.Length - 1)]
            : skill.DefaultAt(level);
        return failed && full > 0 ? Math.Max(1, full / 2) : full;
    }
}
