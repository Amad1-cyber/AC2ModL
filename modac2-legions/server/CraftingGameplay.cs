// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private bool HandleCraftCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words[0].ToLowerInvariant() is not ("@crafting" or "@recipes" or "@recipe" or "@craft" or "@materials" or "@material")) return false;
        if (client.Playing is not { } who || _world is null) return true;
        var catalog = _world.Population.Crafting;
        var argument = words.Length > 1 ? words[1] : "";
        void Tell(string message) => client.Send(Script2002.Chat(message, 8));
        if (words[0].Equals("@crafting", StringComparison.OrdinalIgnoreCase))
        {
            Tell($"Crafting: {catalog.Recipes.Count} recipes, {catalog.Recipes.Values.Count(r => catalog.Unlocked(who, r))} unlocked{(AtCraftingHall(who) ? " (all open here, at the Crafting Hall)" : "")}; " +
                $"{who.CraftProgress.Count(p => p.Value >= CraftCatalog.MasteryCount)} mastered. @recipes all lists the catalog; @recipes starter shows starter gear; @recipes WORD searches; @recipe ID explains one; @craft ID makes it.");
            Tell($"Crafts can fail and use half the materials. {CraftCatalog.MasteryCount} successes master a recipe" +
                (catalog.AllRecipesKnown ? ". Every enabled recipe is known from the start. " : " and unlock its successors. ") +
                "Crafted quality adds weapon damage or armour. Use a nearby vendor or forge; @materials lists raw materials and @material NAME COUNT buys them." +
                (HallWhere() is { Length: > 0 } where ? $" Arwic's Crafting Hall stands {where}: every recipe is open there, with a forge for every craft (@vocations lists them)." : "") +
                (catalog.NativeSkills.Count > 0 ? " @craftskills shows the game's craft skills (the Craft tab) and your free pool of craft experience." : ""));
            return true;
        }
        if (words[0].Equals("@materials", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var material in catalog.Materials.Values.OrderBy(m => m.Name))
                Tell($"{material.Name}: {catalog.UnitPrice(material)} gold per unit; you carry " +
                    $"{who.Items.Where(i => i.Equipped == 0 && i.Entity == material.Entity).Sum(i => (long)i.Quantity)}. @material {material.Name} COUNT buys it at a vendor.");
            return true;
        }
        if (words[0].Equals("@recipes", StringComparison.OrdinalIgnoreCase))
        {
            const int pageSize = 12;
            var page = 1;
            var pageSeparator = argument.LastIndexOf('/');
            if (pageSeparator >= 0 && int.TryParse(argument[(pageSeparator + 1)..], out var requestedPage))
            {
                page = Math.Max(1, requestedPage);
                argument = argument[..pageSeparator].TrimEnd();
            }
            var starter = argument.Equals("starter", StringComparison.OrdinalIgnoreCase);
            var all = argument.Equals("all", StringComparison.OrdinalIgnoreCase) || (catalog.AllRecipesKnown && argument.Length == 0);
            var branch = Vocations.FirstOrDefault(v => v.Equals(argument, StringComparison.OrdinalIgnoreCase));
            var subject = catalog.Recipes.Values.Select(r => r.Subject).FirstOrDefault(s => s.Length != 0 && s.Equals(argument, StringComparison.OrdinalIgnoreCase));
            var matches = all ? catalog.Recipes.Values
                : starter ? catalog.Recipes.Values.Where(r => catalog.IsStarterRecipe(r) && CraftCatalog.HasLevelAndCharges(who, r))
                : subject is not null ? catalog.Recipes.Values.Where(r => r.Subject == subject) : branch is not null
                ? catalog.Recipes.Values.Where(r => VocationOf(r, r.Products.Select(p => _world.Population.ItemTemplates.GetValueOrDefault(p.Entity)).FirstOrDefault(t => t is not null)) == branch)
                : catalog.Find(argument);
            var recipes = matches.OrderBy(r => r.Level).ThenBy(r => r.Name).ThenBy(r => r.Id).ToList();
            if (!all && argument.Length == 0) recipes = recipes.Where(r => RecipeOpen(catalog, who, r) && r.Level <= who.Level).ToList();
            var pages = Math.Max(1, (recipes.Count + pageSize - 1) / pageSize);
            page = Math.Min(page, pages);
            Tell(starter ? $"{recipes.Count} starter recipes available, page {page} of {pages}. At a forge, open the Starter tab or use @bench starter. @recipe ID shows details."
                : $"{recipes.Count} {(all ? "catalogued" : "matching")} recipes, page {page} of {pages}. Use @recipes {(all ? "all" : "SUBJECT")} /PAGE to browse and @recipe ID for details.");
            foreach (var recipe in recipes.Skip((page - 1) * pageSize).Take(pageSize))
            {
                var detail = starter ? $". Makes {string.Join(", ", recipe.Products.Select(p => _world.Population.ItemTemplates[p.Entity].Name))}" +
                    (recipe.Ingredients.Length == 0 ? "; no ingredients needed." : ".")
                    : !RecipeOpen(catalog, who, recipe) ? " (locked: master its preceding recipe, or craft at Arwic's Crafting Hall)."
                    : CraftCatalog.RecipeRequirement(who, recipe) is { } requirement ? $" ({requirement})." : ".";
                Tell($"{recipe.Id}: {recipe.Name}, level {recipe.Level}, {recipe.Gold} gold{detail}");
            }
            return true;
        }
        if (words[0].Equals("@material", StringComparison.OrdinalIgnoreCase))
        {
            var split = argument.LastIndexOf(' ');
            if (split <= 0 || !uint.TryParse(argument[(split + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount is 0 or > CraftCatalog.MaximumPurchase)
            { Tell($"Use @material NAME COUNT, with 1 to {CraftCatalog.MaximumPurchase} units; @materials lists names and prices."); return true; }
            var name = argument[..split].Trim();
            var found = catalog.Materials.Values.Where(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count != 1) { Tell("Name a material exactly as @materials lists it."); return true; }
            if (!CraftStation(client, out var character)) return true;
            var template = found[0];
            var price = amount * catalog.UnitPrice(template);
            if (character.Gold < price) { Tell($"You need {price} gold for those materials."); return true; }
            var stack = MaterialStack(character.Items, template, amount);
            if (stack is null && character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) { Tell("Your backpack is full."); return true; }
            var existing = stack is not null;
            stack ??= CraftCopy(character, template);
            if (!existing) { stack.Quantity = 0; character.Items.Add(stack); }
            stack.Quantity += amount;
            character.Gold -= price;
            _characters.Save();
            RefreshCraftItem(client, stack, existing);
            RefreshPack(client, character);
            Script2002.SendVitals(client, character);
            Tell($"Bought {amount} {template.Name} for {price} gold; this stack now holds {stack.Quantity}.");
            return true;
        }
        CraftRecipe? selected;
        if (uint.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) selected = catalog.Recipes.GetValueOrDefault(id);
        else
        {
            var matches = catalog.Find(argument).ToList();
            selected = argument.Length > 0 ? matches.FirstOrDefault(r => r.Name.Equals(argument, StringComparison.OrdinalIgnoreCase) || r.Class.Equals(argument, StringComparison.OrdinalIgnoreCase))
                ?? (matches.Count == 1 ? matches[0] : null) : null;
        }
        if (selected is not { } chosen) { Tell("Choose one recipe by its numeric ID from @recipes WORD."); return true; }
        if (words[0].Equals("@recipe", StringComparison.OrdinalIgnoreCase))
        {
            Tell($"Recipe {chosen.Id}: {chosen.Name}, level {chosen.Level}, {chosen.Gold} gold. " +
                (chosen.UnavailableReason is { } unavailable ? $"Unavailable: {unavailable}."
                    : RecipeOpen(catalog, who, chosen) ? catalog.Unlocked(who, chosen) ? "Unlocked." : "Open here at the Crafting Hall." : "Locked: master its preceding recipe, or craft at Arwic's Crafting Hall."));
            if (chosen.Ingredients.Length > 0)
                Tell("Ingredients: " + string.Join("; ", chosen.Ingredients.Select(i => $"{i.Amount} {i.Description}")) + ". Only items in the backpack count.");
            if (chosen.Products.Length > 0)
                Tell("Produces: " + string.Join(", ", chosen.Products.Select(p => $"{p.Quantity} {_world.Population.ItemTemplates[p.Entity].Name}")) + ".");
            else Tell(chosen.Description.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? chosen.Name);
            Tell($"Recipe practice: {Math.Min(CraftCatalog.MasteryCount, who.CraftProgress.GetValueOrDefault(chosen.Id))}/{CraftCatalog.MasteryCount}. " +
                "Mastery unlocks: " + string.Join(", ", chosen.Unlocks.Where(catalog.Recipes.ContainsKey).Select(i => $"{catalog.Recipes[i].Name} ({i})").DefaultIfEmpty("none")) + ".");
            return true;
        }
        Craft(client, chosen);
        return true;
    }

    private ErrorType Craft(Connection client, CraftRecipe chosen, IReadOnlyDictionary<uint, ulong>? slots = null)
    {
        var catalog = _world!.Population.Crafting;
        void Tell(string message) => client.Send(Script2002.Chat(message, 8));
        if (chosen.UnavailableReason is { } unavailable)
        { Tell($"{chosen.Name} {unavailable}. Nothing was spent."); return ErrorType.Craft_ActionFailed; }
        // A recipe that makes one of several things (the Legions Practice recipes) draws it now, by its table's weights.
        chosen = chosen.Drawn(SteadyCrafting ? new Random(1) : Random.Shared);
        if (chosen.Operation.Kind == CraftKind.Mine) return UseMiningRecipe(client, chosen);
        if (!CraftStation(client, out var crafter, CraftedAnywhere(chosen))) return ErrorType.Craft_ActionFailed;
        if (DateTimeOffset.UtcNow < crafter.CraftReadyAt) { Tell("Wait a moment before crafting again."); return ErrorType.Craft_ActionsLocked; }
        if (!RecipeOpen(catalog, crafter, chosen)) { Tell("That recipe is locked: master its preceding recipe first, or craft it at Arwic's Crafting Hall, where every recipe is open."); return ErrorType.Craft_RecipeNotKnown; }
        if (crafter.Level < PlayerProgression.Reachable(chosen.Level)) { Tell($"This recipe requires level {PlayerProgression.Reachable(chosen.Level)}."); return ErrorType.Craft_LevelTooLow; }
        if (crafter.Level > chosen.Operation.MaximumLevel) { Tell($"This recipe is for characters up to level {chosen.Operation.MaximumLevel}."); return ErrorType.Craft_LevelTooHigh; }
        if (crafter.CraftProgress.GetValueOrDefault(chosen.Id) >= chosen.UseLimit)
        { Tell("You have already used this recipe."); return ErrorType.Craft_NoChargesLeft; }
        if (crafter.Gold < chosen.Gold) { Tell($"This recipe requires {chosen.Gold} gold."); return ErrorType.Craft_NotEnoughMoney; }

        SavedItem? target = null;
        if (chosen.Operation.KeepsFirstIngredient)
        {
            var ingredient = chosen.Ingredients[0];
            var selected = slots?.GetValueOrDefault(chosen.SlotOrdinals[0]);
            target = crafter.Items.FirstOrDefault(i => (selected is null || selected == i.Id) && ingredient.Accepts(i));
            if (target is null) { Tell($"Crafting needs {ingredient.Description} in your backpack."); return ErrorType.Craft_InvalidIngredients; }
            if (chosen.Operation.Kind == CraftKind.Boost && (chosen.Operation.Improvement is not { } boost || target.CraftBonus(boost.Stat) == 0))
            { Tell("Boosting requires an item that already has that enhancement."); return ErrorType.Craft_MissingRequiredEffect; }
        }
        var plan = CraftCatalog.Plan(crafter, chosen, out var missing, slots, target?.Id ?? 0);
        if (plan is null) { Tell($"Crafting needs {missing}. Nothing was spent."); return ErrorType.Craft_InvalidIngredients; }
        var purified = chosen.Operation.Kind == CraftKind.Purify ? crafter.Items.Single(i => plan.ContainsKey(i.Id)) : null;
        if (purified?.MaterialPurity >= 30) { Tell("That material already has maximum purity."); return ErrorType.Craft_RecipeNotReset; }
        var removed = crafter.Items.Where(i => plan.TryGetValue(i.Id, out var amount) && amount == i.Quantity).ToArray();
        var outputCount = chosen.Products.Sum(p => (long)p.Quantity) + (purified is null ? 0 : 1);
        if (crafter.Items.Count(i => i.Equipped == 0) - removed.Length + outputCount > Backpack.Capacity)
        { Tell("Your backpack has no room for the crafted items. Nothing was spent."); return ErrorType.Craft_CanceledNoRoom; }

        // Vocations, failure rolls and mutations (CraftingVocations.cs, 0.4.75).
        var productTemplate = chosen.Products.Select(p => _world.Population.ItemTemplates.GetValueOrDefault(p.Entity)).FirstOrDefault(t => t is not null);
        var vocation = VocationOf(chosen, productTemplate);
        // A Legions recipe's skill is the game's own craft skill (NativeCraft.cs, build 227): its level rolls the failure and the
        // mutation, and it is what the craft teaches (the Craft tab shows it); the other recipes keep their vocation.
        var nativeSkill = chosen.CraftSkillId != 0 ? catalog.NativeSkills.GetValueOrDefault(chosen.CraftSkillId) : null;
        var vocationLevel = nativeSkill is not null ? crafter.CraftSkills.GetValueOrDefault(nativeSkill.Id)?.Level ?? 0
            : VocationLevel(crafter.VocationXp.GetValueOrDefault(vocation));
        var skillName = nativeSkill?.Name ?? vocation;
        var forge = NearForge(crafter);
        var communal = forge is not null && CraftedAtForge(forge, crafter);
        var failChance = FailurePercent(vocationLevel, chosen.Level, forge is not null);
        var failed = !SteadyCrafting && chosen.Operation.Kind is not (CraftKind.Gamble or CraftKind.Quest) && Random.Shared.Next(100) < failChance;
        var changed = new List<SavedItem>(); var gone = new List<SavedItem>();
        foreach (var pair in plan.Where(p => p.Value > 0))
        {
            var input = crafter.Items.Single(i => i.Id == pair.Key);
            var spent = failed ? (pair.Value + 1) / 2 : pair.Value; // a failure spends half of each material
            input.Quantity -= spent;
            if (input.Quantity == 0) { crafter.Items.Remove(input); gone.Add(input); } else changed.Add(input);
        }
        if (failed)
        {
            var lesson = nativeSkill is not null ? TeachCraftSkill(client, crafter, nativeSkill.Id, NativeCraft.RecipeExperience(nativeSkill, chosen, true))
                : TeachVocation(crafter, vocation, (chosen.Level + 10) / 2);
            if (nativeSkill is null) PoolCraftExperience(client, crafter, (chosen.Level + 10) / 2);
            crafter.CraftReadyAt = DateTimeOffset.UtcNow.AddSeconds(2);
            _characters.Save();
            foreach (var input in gone) client.Send(DestroyObject(input.Id, input.InstanceFor(crafter)));
            foreach (var input in changed) RefreshCraftItem(client, input, true);
            RefreshPack(client, crafter);
            Tell($"The craft of {chosen.Name} failed ({failChance}% at your {skillName} level {vocationLevel}{(forge is not null ? ", halved at the forge" : "")}): " +
                 $"half of each material was spent and nothing made.{(lesson is not null ? " " + lesson : "")}");
            Log.Info($"Crafting: {crafter.Name} failed recipe {chosen.Id} ({failChance}%).");
            CraftEffect(client, crafter, CraftFailEffect);
            if (lesson is not null && nativeSkill is null) CraftEffect(client, crafter, CraftLevelUpEffect); // TeachCraftSkill shows its own
            return ErrorType.Craft_RecipeFailed;
        }
        crafter.Gold -= chosen.Gold;
        var made = new List<SavedItem>(); var mutated = new List<string>(); var properties = new List<string>();
        foreach (var product in chosen.Products)
            for (var count = 0u; count < product.Quantity; count++)
            {
                var output = CraftCopy(crafter, _world.Population.ItemTemplates[product.Entity]);
                if (chosen.Operation.Kind == CraftKind.Create && chosen.CraftSkillId == 0) output.Name = chosen.Name;
                output.NativeName = null; output.CraftedRecipe = chosen.Id;
                output.CraftedBy = crafter.Name;
                output.CraftQuality = chosen.Operation.Kind == CraftKind.Create ? chosen.Quality : 0;
                // The 2002 recipe's own mutation (0.5.3): one retail property of those its BiasProfile names, at its quality's tier.
                if (chosen.Operation.Kind == CraftKind.Create && RetailMutation(chosen, output) is { } property)
                { output.Property = property; properties.Add($"{property.Title} +{property.Percent:0.#}%"); }
                if (!SteadyCrafting && output.CraftQuality > 0 && (output.Mask & Apparel.AllSlots) != 0 && Random.Shared.Next(100) < MutationPercent(vocationLevel, chosen.Level, forge is not null, communal))
                {
                    (output.CraftQuality, output.Name) = Mutate(vocation, output.CraftQuality, output.Name); mutated.Add(output.Name);
                    // A better make is the 2002 recipe's superior outcome: its own crafted bonuses (Fortification, Bloodthirst) for their time.
                    foreach (var effect in chosen.SuperiorEffects)
                    {
                        output.CraftBonuses ??= new();
                        output.CraftBonuses[effect.Stat] = new(effect.Magnitude, DateTimeOffset.UtcNow.AddSeconds(effect.Seconds));
                    }
                }
                crafter.Items.Add(output); made.Add(output);
            }
        if (purified is not null)
        {
            var template = _world.Population.ItemTemplates[purified.Entity];
            var output = CraftCopy(crafter, template);
            output.MaterialQuality = purified.MaterialQuality;
            output.MaterialPurity = purified.MaterialPurity + 1;
            output.Name = $"Purified {GatheredMaterialName(template.Name, output.MaterialQuality)} (+{output.MaterialPurity})";
            output.CraftedRecipe = chosen.Id;
            output.CraftedBy = crafter.Name;
            output.NativeName = null;
            crafter.Items.Add(output); made.Add(output);
        }
        string? specialResult = null;
        if (target is not null)
        {
            if (chosen.Operation.Colours is { } dye)
                target.CraftColours = new(dye);
            if (chosen.Operation.Improvement is { } improvement)
            {
                target.CraftBonuses ??= new();
                target.CraftBonuses[improvement.Stat] = CraftItemBonus.Over(target.CraftBonuses.GetValueOrDefault(improvement.Stat),
                    improvement.Magnitude, DateTimeOffset.UtcNow.AddSeconds(improvement.Seconds));
            }
            specialResult = $"Applied {chosen.Name} to {target.Name}.";
        }
        if (chosen.Operation.Kind == CraftKind.Gamble)
            specialResult = ApplyCraftFortune(client, crafter, chosen);
        var before = crafter.CraftProgress.GetValueOrDefault(chosen.Id);
        crafter.CraftProgress[chosen.Id] = Math.Min(before, 1_000_000) + 1;
        crafter.CraftReadyAt = DateTimeOffset.UtcNow.AddSeconds(2);
        var learned = new List<CraftRecipe>();
        if (before < CraftCatalog.MasteryCount && crafter.CraftProgress[chosen.Id] >= CraftCatalog.MasteryCount)
            foreach (var next in chosen.Unlocks.Where(catalog.InitiallyLocked.Contains))
                if (crafter.KnownRecipes.Add(next)) learned.Add(catalog.Recipes[next]);
        _characters.Save();
        foreach (var input in removed) client.Send(DestroyObject(input.Id, input.InstanceFor(crafter)));
        foreach (var input in changed) RefreshCraftItem(client, input, true);
        if (target is not null) RefreshCraftItem(client, target, true);
        foreach (var output in made) RefreshCraftItem(client, output, false);
        RefreshPack(client, crafter);
        Script2002.SendVitals(client, crafter);
        var taught = nativeSkill is not null
            ? TeachCraftSkill(client, crafter, nativeSkill.Id, (ulong)(NativeCraft.RecipeExperience(nativeSkill, chosen, false) * (communal ? 1.25 : 1)))
            : TeachVocation(crafter, vocation, (uint)((chosen.Level + 10) * (communal ? 1.25 : 1)));
        if (nativeSkill is null) PoolCraftExperience(client, crafter, (uint)((chosen.Level + 10) * (communal ? 1.25 : 1)));
        _characters.Save();
        Tell((specialResult ?? $"Crafted {chosen.Name}: {made.Count} item(s).") + $" Practice {Math.Min(CraftCatalog.MasteryCount, crafter.CraftProgress[chosen.Id])}/{CraftCatalog.MasteryCount}." +
             (properties.Count > 0 ? $" Its 2002 mutation: {string.Join(", ", properties.Distinct())}." : "") +
             (mutated.Count > 0 ? $" It came out better than its recipe: {string.Join(", ", mutated)}!" : "") +
             (communal ? " (The forge's communal bonus helped.)" : "") + (taught is not null ? " " + taught : ""));
        if (before < CraftCatalog.MasteryCount && crafter.CraftProgress[chosen.Id] >= CraftCatalog.MasteryCount)
            Tell($"You mastered {chosen.Name}." + (learned.Count > 0 ? " Unlocked: " + string.Join(", ", learned.Select(r => $"{r.Name} ({r.Id})")) + "." : ""));
        Log.Info($"Crafting: {crafter.Name} made recipe {chosen.Id}, using {plan.Values.Sum(q => (long)q)} units and {chosen.Gold} gold.");
        CraftEffect(client, crafter, mutated.Count > 0 ? CraftSuccessHighEffect : properties.Count > 0 || communal ? CraftSuccessMidEffect : CraftSuccessLowEffect);
        if (taught is not null && nativeSkill is null) CraftEffect(client, crafter, CraftLevelUpEffect); // TeachCraftSkill shows its own
        ExcavationCrafted(client, crafter, chosen); // the Cragstone Library Seal made whole (CragstoneExcavation.cs)
        return 0;
    }

    /// <summary>
    /// The 2002 game's own crafting effects (portal.dat 0x1E000057, the effect table every player body names; build 221's sound pass):
    /// craft_fail for a failed craft, craft_success_low for a plain one, craft_success_mid when the 2002 recipe's mutation or a communal
    /// forge's bonus took part, craft_success_high when it came out better than its recipe, and craftlevelup when a crafting vocation
    /// reaches a new level. In the 2002 data they are light effects on the crafter, without a sound of their own; those around see them.
    /// </summary>
    internal const uint CraftFailEffect = 0x4100051C, CraftSuccessLowEffect = 0x4100051D, CraftSuccessMidEffect = 0x4100051E,
        CraftSuccessHighEffect = 0x4100051F, CraftLevelUpEffect = 0x41000499;

    private void CraftEffect(Connection client, SavedCharacter crafter, uint effect)
    {
        if (client.SceneReady && client.Playing == crafter) BroadcastPlayer(client, DoFx(crafter.Id, crafter.Instance, ++client.BehaviorStamp, effect));
    }

    /// <param name="anywhere">A recipe made without a workbench (the Old Cragstone Library Seal's: CragstoneExcavation.cs).</param>
    private bool CraftStation(Connection client, out SavedCharacter who, bool anywhere = false)
    {
        who = null!;
        if (client.Playing is not { Health: > 0 })
        { client.Send(Script2002.Chat("You must be alive to craft or buy materials.")); return false; }
        var character = client.Playing!;
        if (!anywhere && !TryCurrentShop(client, out _, out _) && NearForge(character) is null)
        { client.Send(Script2002.Chat("Double-click a nearby vendor first, or stand at a Communal Forge; crafting and material purchases use a workbench.")); return false; }
        if (client.Attacking || _world!.Population.Actors.Values.Any(a => a.IsCreature && a.Health > 0 && a.Attacker == character.Id))
        { client.Send(Script2002.Chat("Leave combat before crafting or buying materials.")); return false; }
        who = character; return true;
    }

    private static SavedItem CraftCopy(SavedCharacter who, SavedItem template) => CopyOf(template, NextCharacterItemId(who));

    private void RefreshCraftItem(Connection client, SavedItem item, bool existing)
    {
        if (existing)
        {
            client.Send(DestroyObject(item.Id));
            item.Instance = unchecked((ushort)(item.InstanceFor(client.Playing!) + 1));
            if (item.Instance == 0) item.Instance = 1;
        }
        client.Send(Script2002.Item(client.Playing!, item));
    }

    /// <summary>
    /// A crafted item's retail property (0.5.3): one of the families its 2002 recipe's BiasProfile names that the item can carry,
    /// each as likely (the data weighs them all 1000), at the tier of the profile's quality; the replays' steady crafting takes the
    /// first family and the range's least.
    /// </summary>
    private ItemProperty? RetailMutation(CraftRecipe recipe, SavedItem output)
    {
        if (_world is null || recipe.MutationFamilies.Length == 0) return null;
        var families = RetailItemProperties.FamiliesFor(output).Where(recipe.MutationFamilies.Contains).ToArray();
        if (families.Length == 0) return null;
        var family = SteadyCrafting ? families[0] : families[Random.Shared.Next(families.Length)];
        return _world.Population.ItemProperties.Roll(family, RetailItemProperties.TierOfQuality(recipe.MutationQuality), SteadyCrafting ? null : Random.Shared);
    }

    private static uint CraftWeaponBonus(SavedCharacter who) => (uint)(who.Items.FirstOrDefault(i => i.Equipped == 0x40)?.Bonus ?? 0); // crafted quality and treasure grade

    private void AddCraftIngredient(Connection client, ulong itemId, uint ordinal, uint recipeId, uint? spinner = null)
    {
        var recipe = NativeCraftRecipe(recipeId, spinner.HasValue)?.AtLevel(spinner);
        var item = client.Playing!.Items.FirstOrDefault(i => i.Id == itemId);
        var index = recipe is null ? -1 : Array.IndexOf(recipe.SlotOrdinals, ordinal);
        var ingredient = index < 0 ? null : recipe!.Ingredients[index];
        var error = recipe is null ? ErrorType.Craft_InvalidRecipe
            : recipe.UnavailableReason is not null ? ErrorType.Craft_ActionFailed
            : ingredient is null ? ErrorType.Craft_MissingOrdinal
            : item is null || !ingredient.Accepts(item) ? ErrorType.Craft_InvalidIngredients
            : (ulong)item.Quantity * ingredient.Rating(item) < ingredient.Amount ? ErrorType.Craft_NotEnoughQuantity
            : 0;
        client.Send(Script2002.Call(0x82060016, Script2002.Build(data =>
        {
            Script2002.Integer(data, (uint)error);
            if (spinner is { } value) Script2002.Integer(data, value);
            Script2002.Identity(data, itemId);
            Script2002.Integer(data, ordinal);
            Script2002.Integer(data, recipeId);
        })));
    }

    private void ExecuteCraftRequest(Connection client, AC2Reader data)
    {
        // The first argument is what the game has selected (the item clicked last, or nothing), not the player: the real game sent its
        // selected Iron there, and an empty identity with nothing selected (5 December 2026, your Peasant's Sword (Basic) refused with
        // "One or more of your ingredients is invalid": until build 219 only the player's own identity was taken, which the game never
        // sends). The ingredient table is a single ALHash whose keys are the ingredient slots and whose values are backpack item identities.
        if (data.BaseStream.Length - data.BaseStream.Position < 20) return;
        var recipeOffset = data.BaseStream.Length - 8;
        var start = data.BaseStream.Position;
        data.BaseStream.Position = recipeOffset;
        if (data.ReadUInt32() != 1) return;
        var recipeId = data.ReadUInt32();
        data.BaseStream.Position = start;
        var error = ErrorType.Craft_InvalidRecipe;
        var usesDataId = recipeId >> 24 == 0x6F;
        var slotEnd = usesDataId ? recipeOffset - 8 : recipeOffset;
        var hasSpinner = false;
        uint? spinner = null;
        if (usesDataId && slotEnd >= start)
        {
            data.BaseStream.Position = slotEnd;
            hasSpinner = data.ReadUInt32() == 1;
            // The level the crafter chose with the Craft tab's spinner: a dynamic ingredient's amount follows it (CraftRecipe.AtLevel).
            if (hasSpinner) spinner = data.ReadUInt32();
            data.BaseStream.Position = start;
        }
        if ((!usesDataId || hasSpinner) && NativeCraftRecipe(recipeId, usesDataId) is { } listed)
        {
            var recipe = listed.AtLevel(spinner);
            if (recipe.UnavailableReason is not null) error = Craft(client, recipe);
            else if (ReadCraftSlots(data, slotEnd, listed.SlotOrdinals) is { } slots) error = Craft(client, recipe, slots);
            else
            {
                error = ErrorType.Craft_InvalidIngredients;
                client.Send(Script2002.Chat($"Fill the ingredient slots for {recipe.Name}: {string.Join(", ", recipe.Ingredients.Select(i => $"{i.Amount} {i.Description}"))}. Nothing was spent.", 8));
            }
        }
        client.Send(Script2002.Call(0x8206001C, Script2002.Build(reply =>
        {
            Script2002.Integer(reply, 1);
            Script2002.Integer(reply, (uint)error);
            Script2002.Integer(reply, recipeId);
        })));
    }

    private static Dictionary<uint, ulong>? ReadCraftSlots(AC2Reader data, long end, uint[] ordinals)
    {
        if (end - data.BaseStream.Position < 20 || data.ReadUInt32() != 2) return null;
        data.ReadUInt64(); // the game's selection: the ingredients are the table's
        if (data.ReadUInt32() != 5) return null;
        var objects = data.ReadUInt32();
        if (objects == 0 && ordinals.Length == 0 && data.BaseStream.Position == end) return new();
        if (objects != 1 || end - data.BaseStream.Position < 24 || data.ReadUInt32() == Script2002.Null ||
            data.ReadUInt32() != 0x44000100 || data.ReadUInt32() != 0 || data.ReadUInt32() != 0xFFFF0008)
            return null;
        // The slots the game filled: every one of the recipe's, or fewer when the chosen level leaves some ingredients out (the
        // recipe at that level then asks for what it still needs: CraftCatalog.Plan).
        var count = data.ReadUInt32() & 0xFFFF;
        if (count > ordinals.Length || end - data.BaseStream.Position != 12 * count + 4) return null;
        var slots = new Dictionary<uint, ulong>(ordinals.Length);
        for (var i = 0; i < count; i++)
        {
            var ordinal = data.ReadUInt32();
            var itemId = data.ReadUInt64();
            if (!ordinals.Contains(ordinal) || !slots.TryAdd(ordinal, itemId)) return null;
        }
        return data.ReadUInt32() == 0 ? slots : null;
    }

    private CraftRecipe? NativeCraftRecipe(uint id, bool usesDataId)
    {
        var recipe = _world?.Population.Crafting.Recipes.GetValueOrDefault(id);
        return usesDataId ? recipe is { CraftSkillId: not 0 } ? recipe : null
            : id < FirstArmouryRecipe ? recipe : null;
    }

    /// <summary>
    /// The Craft tab's registry, a quarter second after the scene is ready. On by default since build 227: the real game showed the
    /// game's craft skills with it (10 December 2026, under MODAC2_EXP=craftregistry, which the launcher does not set).
    /// MODAC2_EXP=nocraftregistry or MODAC2_DIAG_OMIT=craftrecipes leave it out.
    /// </summary>
    private void StartCraftKnowledge(Connection client)
    {
        if (_world?.Population.Crafting.NativeSkills.Count is not > 0 || Omitted("craftrecipes") ||
            Experiment.Has("nocraftregistry")) return;
        client.CraftRecipesAt = Elapsed + 0.25f;
    }

    private void TickCraftKnowledge(Connection client, float elapsed)
    {
        if (client.CraftRecipesAt == 0 || elapsed < Math.Max(client.CraftRecipesAt, client.KeepSceneUntil) ||
            client.OutstandingPackets >= 32 || client.Playing is not { } character || _world is null) return;
        client.CraftRecipesAt = 0;
        // Every craft skill known (level 1), so the Craft tab lists them all and every recipe under them (NativeCraft.KnowAll).
        if (NativeCraft.KnowAll(character, _world.Population.Crafting) is > 0 and var learnt)
        {
            _characters.Save();
            Log.Info($"Crafting: {character.Name} now knows {learnt} more craft skill(s) at level 1, so the Craft tab lists them all.");
        }
        client.Send(NativeCraft.Registry(_world.Population.Crafting, character));
        client.CraftRegistrySent = true;
        Script2002.SendCraftExperience(client, character);
        // No recipe book at the arrival any more (10 December 2026, your "the book to not be on the floor, for it to work in the
        // crafts section of the UI"): the Craft tab lists every recipe itself. @recipebook still opens the book on request.
    }

    /// <summary>
    /// The Craft tab's raise (the 7160 game's 0x8206002E: the skill's data ID; AC2RE's RequestRaiseCraftSkill is 0x82060022): the
    /// skill's next level from the free pool (NativeCraft.Raise). The skill's record is sent back either way, so the tab shows what is so.
    /// </summary>
    private void RaiseCraftSkill(Connection client, uint skillId)
    {
        if (client.Playing is not { } who || _world is null) return;
        void Tell(string line) => client.Send(Script2002.Chat(line, 8));
        if (!_world.Population.Crafting.NativeSkills.TryGetValue(skillId, out var skill))
        {
            Tell("That craft skill is not part of this world's crafting.");
            Log.Info($"Crafting: {who.Name} asked to raise unknown craft skill 0x{skillId:X8}.");
            return;
        }
        var refused = NativeCraft.Raise(who, skill, out var fromPool, out var fromSkills);
        if (refused is null) _characters.Save();
        if (client.CraftRegistrySent) client.Send(NativeCraft.SkillUpdate(who, skill));
        Script2002.SendCraftExperience(client, who);
        if (fromSkills > 0) Script2002.SendExperience(client, who); // the unspent skill experience the raise used
        var level = who.CraftSkills.GetValueOrDefault(skill.Id)?.Level ?? 0;
        if (refused is not null) { Tell(refused); return; }
        var paid = fromSkills == 0 ? $"{fromPool:#,0} from your free craft pool"
            : fromPool == 0 ? $"{fromSkills:#,0} of your unspent skill experience"
            : $"{fromPool:#,0} from your free craft pool and {fromSkills:#,0} of your unspent skill experience";
        Tell($"Your {skill.Name} is now level {level} ({(fromPool + fromSkills == 0 ? "no cost" : paid)})." + (level < skill.MaximumLevel
            ? $" The next level takes {skill.Cost(level):#,0}; your free craft pool holds {who.AvailableCraftExperience:#,0} and your unspent skill experience {who.AvailableExperience:#,0}."
            : " That is its highest level."));
        Log.Info($"Crafting: {who.Name} raised {skill.Name} to level {level} ({fromPool} from the pool, {fromSkills} skill experience; " +
                 $"{who.AvailableCraftExperience} left in the pool, {who.AvailableExperience} unspent).");
        CraftEffect(client, who, CraftLevelUpEffect);
    }

    /// <summary>
    /// A gathering action's lesson for the game's craft skill of that name (Butchery, Mining: Iron, ...): its default table at the
    /// thing's level (a beast's), or else at the skill's own level (the game's daily amounts are about 90 such lessons at each level).
    /// </summary>
    private string? TeachGatheringSkill(Connection client, SavedCharacter who, string skillName, uint? level = null)
    {
        if (_world?.Population.Crafting.NativeSkills.Values.FirstOrDefault(s => s.Name == skillName) is not { } skill) return null;
        var at = level ?? who.CraftSkills.GetValueOrDefault(skill.Id)?.Level ?? 1;
        return TeachCraftSkill(client, who, skill.Id, skill.DefaultAt(Math.Max(1, at)));
    }

    /// <summary>The game's craft skill a mining stone teaches, by the tool that suits it.</summary>
    private static string MiningSkillOf(MineKind kind) => kind.BestTool switch
    {
        "Pickaxe" => "Mining: Iron", "Chisel" => "Mining: Crystal", "Mattock" => "Mining: Stone", _ => "Mining: Wood",
    };

    /// <summary>
    /// The engine's own recipes (the vocations) also fill the Craft tab's free pool in a Legions world: a fifth of the experience they
    /// teach (at least 1), so crafting at the Hall pays for raising the game's craft skills.
    /// </summary>
    private void PoolCraftExperience(Connection client, SavedCharacter who, uint amount)
    {
        if (_world?.Population.Crafting.NativeSkills.Count is not > 0 || amount == 0) return;
        var taught = ServerRules.Current.ScaleCraftExperience(amount); // the world's craft experience rate (rules.json)
        who.TotalCraftExperience += taught;
        who.AvailableCraftExperience += Math.Max(1, taught / 5);
        if (client.Playing == who) Script2002.SendCraftExperience(client, who);
    }

    /// <summary>
    /// Craft experience for using one of the game's craft skills (NativeCraft.Learn), with the Craft tab's record and stats; a line
    /// for the chat, or null when nothing was taught.
    /// </summary>
    private string? TeachCraftSkill(Connection client, SavedCharacter who, uint skillId, ulong experience)
    {
        if (_world is null || experience == 0 || !_world.Population.Crafting.NativeSkills.TryGetValue(skillId, out var skill)) return null;
        var lesson = NativeCraft.Learn(who, skill, experience, DateTimeOffset.UtcNow);
        if (lesson.Earned == 0) return null;
        if (client.CraftRegistrySent && client.Playing == who) client.Send(NativeCraft.SkillUpdate(who, skill));
        if (client.Playing == who) Script2002.SendCraftExperience(client, who);
        var level = who.CraftSkills.GetValueOrDefault(skill.Id)?.Level ?? 0;
        if (lesson.LevelsGained > 0) CraftEffect(client, who, CraftLevelUpEffect);
        return $"{skill.Name}: +{lesson.Earned} craft experience ({lesson.ToSkill} toward level {Math.Min(level + 1, skill.MaximumLevel)}, {lesson.ToPool} to your free pool" +
            (lesson.Percent < 100 ? $"; learning at {lesson.Percent}% after today's practice" : "") + ")." +
            (lesson.LevelsGained > 0 ? $" {skill.Name} is now level {level}!" : "");
    }
}
