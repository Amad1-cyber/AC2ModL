// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// The crafting bench window (0.4.91, your "create a GUI for crafting/selling/buying/trading": the shop was the first; this is crafting).
/// The 2002 game has a Craft tab of its own (the server fills it with every recipe the game has an object for), but it cannot show the
/// armoury's 631 recipes (Kingsland's own: the game has no Recipe object for them) and never showed what a character can make right now.
/// So a double-click on a forge (a Communal Forge, or the Crafting Hall's) opens a window in the game's square loot window, as a vendor's
/// stock does (<see cref="ShopWindowGameplay"/>):
/// <list type="bullet">
/// <item>its first six places are its tabs, two rows of the game's three-wide window: Weapons, Armour, Tailoring, Jewelry, Alchemy and
/// Tools (the vocations of <see cref="Vocations"/>). A double-click on a tab opens its recipes, and on the open tab again turns to its
/// next page; the tab that opens first is the first with a recipe you can make now;</item>
/// <item>the other 26 places are the open tab's recipes (those open to the character at their level), the ones they can make now first,
/// each with the icon of what it makes and named "Iron Sword (L12): 2 Iron Ingot, 1 Leather; 35 gold - READY" or "... - needs 1 more
/// Leather". Taking one (a double-click, or dragging it to the pack) crafts it as @craft does (the same rolls, forge bonus, mastery),
/// and the window is made again with what is left in the pack.</item>
/// </list>
/// Examining a place says more (the recipe's ingredients, product, failure chance and practice). The window closes when its crafter
/// walks away from the forge or travels. @bench [TAB] opens it at the forge within reach; @benchtake N (a development world) takes the
/// Nth recipe as a drag does, for the real-game check. The forges are containers to the game (a chest's entity and type, drawn as the
/// forge): a window opened on the Ore Mine they were first made from never appeared in the real game.
/// </summary>
internal sealed partial class GameServer
{
    internal const int BenchWindowSize = 32, BenchTitleCount = 6, BenchRecipePlaces = BenchWindowSize - BenchTitleCount;
    private ulong _nextBenchItem = 0x8194000000000000UL;

    /// <summary>The window's tabs, in its first places; a vocation of <see cref="Vocations"/> each.</summary>
    internal static readonly (string Word, string Vocation)[] BenchTabs =
    [
        ("Weapons", "Weaponcraft"), ("Armour", "Armorcraft"), ("Tailoring", "Tailoring"),
        ("Jewelry", "Jewelcraft"), ("Alchemy", "Alchemy"), ("Tools", "Toolmaking"),
    ];

    /// <summary>The picture of each tab's place in the window, in the order of <see cref="BenchTabs"/> (icons the installed data draws).</summary>
    private static readonly string[] BenchTabIcons = ["0x41004430", "0x41000694", "0x410005B8", "0x41005478", "0x4100430C", "0x41001B15"];

    /// <summary>One recipe of a tab: whether this character has everything for it in the pack now, and what is missing if not.</summary>
    private sealed record BenchRecipe(CraftRecipe Recipe, bool Ready, string Missing, SavedItem? Product);

    private static string BenchTabOf(int tab) => BenchTabs[tab].Vocation;

    /// <summary>The recipes of a vocation that are open to this character now: the ones they can make first, then by level and name.</summary>
    private List<BenchRecipe> BenchRecipes(SavedCharacter who, string vocation)
    {
        var catalog = _world!.Population.Crafting;
        var templates = _world.Population.ItemTemplates;
        var list = new List<BenchRecipe>();
        foreach (var recipe in catalog.Recipes.Values)
        {
            if (recipe.Operation.Kind == CraftKind.Mine) continue;
            var product = recipe.Products.Select(p => templates.GetValueOrDefault(p.Entity)).FirstOrDefault(t => t is not null);
            if (VocationOf(recipe, product) != vocation) continue;
            if (!RecipeOpen(catalog, who, recipe) || recipe.Level > who.Level || who.Level > recipe.Operation.MaximumLevel) continue;
            if (who.CraftProgress.GetValueOrDefault(recipe.Id) >= recipe.UseLimit) continue;
            list.Add(BenchReady(who, recipe, product));
        }
        return [.. list.OrderByDescending(r => r.Ready).ThenBy(r => r.Recipe.Level).ThenBy(r => r.Recipe.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Recipe.Id)];
    }

    private static BenchRecipe BenchReady(SavedCharacter who, CraftRecipe recipe, SavedItem? product)
    {
        ulong retained = 0;
        if (recipe.Operation.KeepsFirstIngredient && recipe.Ingredients.Length > 0)
        {
            var target = who.Items.FirstOrDefault(i => recipe.Ingredients[0].Accepts(i));
            if (target is null) return new(recipe, false, $"1 {recipe.Ingredients[0].Description} to work on", product);
            retained = target.Id;
        }
        var plan = CraftCatalog.Plan(who, recipe, out var missing, null, retained);
        if (plan is null) return new(recipe, false, missing, product);
        if (who.Gold < recipe.Gold) return new(recipe, false, $"{recipe.Gold - who.Gold} more gold", product);
        return new(recipe, true, "", product);
    }

    /// <summary>A recipe's place in the window: its name and level, what it takes, and whether it can be made now (kept short: the window's names are one line).</summary>
    private static string BenchLabel(BenchRecipe row)
    {
        var recipe = row.Recipe;
        var needs = string.Join(", ", recipe.Ingredients.Select(i => $"{i.Amount} {i.Description}"));
        var gold = recipe.Gold > 0 ? $"; {recipe.Gold} gold" : "";
        var state = row.Ready ? "READY" : "needs " + row.Missing;
        var label = $"{recipe.Name} (L{recipe.Level}): {needs}{gold} - {state}";
        if (label.Length <= 118) return label;
        var head = $"{recipe.Name} (L{recipe.Level}): ";
        var tail = $"{gold} - {state}";
        var room = Math.Max(8, 118 - head.Length - tail.Length - 3);
        return head + (needs.Length > room ? needs[..room] + "..." : needs) + tail;
    }

    /// <summary>Opens the bench at a forge (the old window first closed): its tabs, then the open tab's recipes.</summary>
    private void OpenCraftBench(Connection client, WorldActor forge, string? tab = null)
    {
        if (_world is null || client.Playing is not { } who) return;
        CloseCraftBench(client, tell: false);
        CloseShopWindow(client, tell: false);
        client.BenchForge = forge.Id;
        client.BenchPage = 0;
        var chosen = -1;
        if (tab is { Length: > 0 })
            chosen = Array.FindIndex(BenchTabs, t => t.Word.StartsWith(tab, StringComparison.OrdinalIgnoreCase) || t.Vocation.StartsWith(tab, StringComparison.OrdinalIgnoreCase));
        if (chosen < 0)
        {
            // The first tab with something to make now (else Weapons).
            chosen = 0;
            for (var t = 0; t < BenchTabs.Length; t++)
                if (BenchRecipes(who, BenchTabOf(t)).Any(r => r.Ready)) { chosen = t; break; }
        }
        client.BenchTab = chosen;
        ShowCraftBench(client, forge);
        client.Send(Script2002.Chat($"{forge.Name}: double-click a recipe to craft it, a tab to open it (the open tab again turns its page). Ready ones have everything in your pack; the rest say what is missing.", 8));
    }

    /// <summary>The window as it is now: every place sent, then the window announced.</summary>
    private void ShowCraftBench(Connection client, WorldActor forge)
    {
        var who = client.Playing!;
        foreach (var old in client.BenchItems.Keys) client.Send(DestroyObject(old));
        client.BenchItems.Clear();
        var byTab = new Dictionary<int, List<BenchRecipe>>();
        for (var t = 0; t < BenchTabs.Length; t++) byTab[t] = BenchRecipes(who, BenchTabOf(t)); // once for all the tabs: each is a pass over every recipe
        var rows = byTab[client.BenchTab];
        var pages = Math.Max(1, (rows.Count + BenchRecipePlaces - 1) / BenchRecipePlaces);
        client.BenchPage = Math.Clamp(client.BenchPage, 0, pages - 1);
        var shownRows = rows.Skip(client.BenchPage * BenchRecipePlaces).Take(BenchRecipePlaces).ToList();
        var fallback = _world!.Population.ItemTemplates.GetValueOrDefault(ShopTitleDefinition) ?? _world.Population.ItemTemplates.Values.First();
        for (var t = 0; t < BenchTabs.Length; t++)
        {
            // A tab looks like what its vocation makes (its first recipe's product); the open one is marked.
            var model = byTab[t].Select(r => r.Product).FirstOrDefault(p => p is not null) ?? fallback;
            var word = BenchTabs[t].Word;
            var name = t == client.BenchTab
                ? $"[{word}] {byTab[t].Count(r => r.Ready)} ready of {byTab[t].Count}" + (pages > 1 ? $" - page {client.BenchPage + 1} of {pages}, double-click for the next" : "")
                : $"{word} - {byTab[t].Count(r => r.Ready)} ready of {byTab[t].Count} - double-click to open";
            var title = new SavedItem { Id = _nextBenchItem++, Entity = model.Entity, Visual = model.Visual, Implement = model.Implement, Mask = model.Mask, Hand = model.Hand, Name = name };
            title.TakeDefinitionFrom(model); title.Authored = true; title.NativeName = null; title.Name = name; title.Quantity = 1;
            if (KnownIcon(BenchTabIcons[t]) is var tabIcon and not 0) title.Icon = tabIcon; // 0.4.92: a tab's own picture (a sword, a breastplate, a robe, a ring, a vial, a pickaxe)
            client.BenchItems[title.Id] = (-1 - t, title);
            client.Send(Script2002.CorpseItem(forge, title));
        }
        foreach (var row in shownRows)
        {
            var model = row.Product ?? fallback;
            var shown = new SavedItem { Id = _nextBenchItem++, Entity = model.Entity, Visual = model.Visual, Implement = model.Implement, Mask = model.Mask, Hand = model.Hand, Name = model.Name };
            shown.TakeDefinitionFrom(model); shown.Authored = true; shown.NativeName = null; shown.Name = BenchLabel(row); shown.Quantity = 1;
            client.BenchItems[shown.Id] = ((int)row.Recipe.Id, shown);
            client.Send(Script2002.CorpseItem(forge, shown));
        }
        client.Send(Script2002.OpenedLoot(forge.Id, client.BenchItems.Keys));
    }

    /// <summary>The forge whose bench is open to this client, if it is still in reach; else null.</summary>
    private WorldActor? BenchForgeOf(Connection client) =>
        client.BenchForge != 0 && client.Visible.Contains(client.BenchForge) && _world?.Population.Actors.TryGetValue(client.BenchForge, out var forge) == true ? forge : null;

    /// <summary>Closes the window: its places go (while the forge is still in view), then the window.</summary>
    private void CloseCraftBench(Connection client, bool tell = true)
    {
        if (client.BenchForge == 0) return;
        var forge = client.BenchForge;
        if (client.Visible.Contains(forge))
        {
            foreach (var id in client.BenchItems.Keys) client.Send(DestroyObject(id));
            client.Send(Script2002.ClosedLoot(forge));
        }
        client.BenchItems.Clear();
        client.BenchForge = 0;
        if (tell) client.Send(Script2002.Chat("The crafting bench is closed.", 8));
    }

    /// <summary>What a place in the window says when it is examined or double-clicked: its lines.</summary>
    private List<string> BenchLines(Connection client, int code)
    {
        var who = client.Playing!;
        if (code < 0)
        {
            var t = -1 - code;
            var rows = BenchRecipes(who, BenchTabOf(t));
            var tabLevel = VocationLevel(who.VocationXp.GetValueOrDefault(BenchTabs[t].Vocation));
            var pages = Math.Max(1, (rows.Count + BenchRecipePlaces - 1) / BenchRecipePlaces);
            return [$"{BenchTabs[t].Word} ({BenchTabs[t].Vocation} {tabLevel}):{rows.Count} recipes open to you at level {who.Level}, {rows.Count(r => r.Ready)} ready now" +
                    (t == client.BenchTab ? $"; page {client.BenchPage + 1} of {pages}, double-click to turn the page." : ". Double-click to open them."),
                    "A forge halves the chance to fail and helps the make come out better. @recipes WORD lists every recipe; @materials and @material NAME COUNT buy materials."];
        }
        var catalog = _world!.Population.Crafting;
        if (!catalog.Recipes.TryGetValue((uint)code, out var recipe)) return ["That recipe is no longer available."];
        var product = recipe.Products.Select(p => _world.Population.ItemTemplates.GetValueOrDefault(p.Entity)).FirstOrDefault(t => t is not null);
        var vocation = VocationOf(recipe, product);
        var level = VocationLevel(who.VocationXp.GetValueOrDefault(vocation));
        var ready = BenchReady(who, recipe, product);
        var forgeNear = NearForge(who) is not null;
        var lines = new List<string>
        {
            $"Recipe {recipe.Id}: {recipe.Name}, level {recipe.Level}{(recipe.Gold > 0 ? $", {recipe.Gold} gold" : "")}. {vocation}.",
            "Ingredients: " + (recipe.Ingredients.Length > 0 ? string.Join("; ", recipe.Ingredients.Select(i => $"{i.Amount} {i.Description}")) : "none") + ". Only items in the backpack count.",
        };
        if (recipe.Products.Length > 0)
            lines.Add("Produces: " + string.Join(", ", recipe.Products.Select(p => $"{p.Quantity} {_world.Population.ItemTemplates[p.Entity].Name}")) + ".");
        else lines.Add(recipe.Description.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? recipe.Name);
        lines.Add(ready.Ready ? "You can make it now." : $"You cannot make it yet: you need {ready.Missing}.");
        lines.Add($"Chance to fail: {FailurePercent(level, recipe.Level, forgeNear)}% at your {vocation} level {level}{(forgeNear ? " (halved at the forge)" : "")}; a failure spends half of each material. " +
                  $"Practice {Math.Min(CraftCatalog.MasteryCount, who.CraftProgress.GetValueOrDefault(recipe.Id))}/{CraftCatalog.MasteryCount}.");
        return lines;
    }

    /// <summary>Opens a tab or turns the page (the window made again), or crafts a recipe; true when the place was a tab or a recipe of the window.</summary>
    private bool BenchChoose(Connection client, int code)
    {
        if (BenchForgeOf(client) is not { } forge || client.Playing is not { } who) return false;
        if (code < 0)
        {
            var t = -1 - code;
            if (t < 0 || t >= BenchTabs.Length) return true;
            var rows = BenchRecipes(who, BenchTabOf(t));
            var pages = Math.Max(1, (rows.Count + BenchRecipePlaces - 1) / BenchRecipePlaces);
            var turned = t == client.BenchTab; // the open tab again: its next page
            if (turned) client.BenchPage = (client.BenchPage + 1) % pages;
            else { client.BenchTab = t; client.BenchPage = 0; }
            ShowCraftBench(client, forge);
            client.Send(Script2002.Chat(rows.Count == 0
                ? $"{BenchTabs[t].Word}: no {BenchTabs[t].Vocation} recipes are open to you at level {who.Level} (the Crafting Hall of Arwic opens every recipe; mastering a recipe unlocks its successors)."
                : $"{BenchTabs[t].Word}: {rows.Count} recipes open to you, {rows.Count(r => r.Ready)} ready now" + (pages > 1 ? $"; page {client.BenchPage + 1} of {pages}." : "."), 8));
            return true;
        }
        if (_world!.Population.Crafting.Recipes.GetValueOrDefault((uint)code) is not { } recipe)
        { client.Send(Script2002.Chat("That recipe is no longer available.", 8)); ShowCraftBench(client, forge); return true; }
        Craft(client, recipe); // says what happened, as @craft does
        ShowCraftBench(client, forge); // made again with what the pack holds now
        return true;
    }

    /// <summary>A loot request about the open bench: taking a place crafts it or opens it; closing closes it. False when it is not one.</summary>
    private bool HandleBenchWindowRequest(Connection client, LootRequest request)
    {
        if (client.BenchForge == 0 || request.Container != client.BenchForge) return false;
        if (request.Function == 0x820E0047) { CloseCraftBench(client, tell: false); return true; }
        if (request.Function != 0x820E0036 || request.Item is not { } itemId) { RejectBench(client, request, "Take one recipe at a time from the bench."); return true; }
        if (client.Playing is not { Health: > 0 } character || BenchForgeOf(client) is not { } forge || WorldPopulation.Distance(Position(character), forge.At) > ForgeReach)
        { RejectBench(client, request, "Stand at the forge to craft."); CloseCraftBench(client, tell: false); return true; }
        if (!client.BenchItems.TryGetValue(itemId, out var entry)) { RejectBench(client, request, "That recipe is no longer in the window: double-click the forge again."); return true; }
        RejectBench(client, request, null); // the shown thing never moves to the pack: the game is told the move did not happen, then the craft's own items arrive
        BenchChoose(client, entry.Code);
        return true;
    }

    private static void RejectBench(Connection client, LootRequest request, string? reason)
    {
        if (request.MoveData is not null) client.Send(Script2002.LootMoved(request, error: 1032));
        if (request.UseTarget is { } target) client.Send(Script2002.ItemUsed(client.Playing!.Id, request.Item!.Value, target));
        if (reason is not null) client.Send(Script2002.Chat(reason));
    }

    /// <summary>A double-click on a place in the bench window: crafted or opened, as a drag to the pack would.</summary>
    private bool UseBenchItem(Connection client, ulong itemId, ulong useTarget)
    {
        if (itemId >> 48 != 0x8194 || client.BenchForge == 0 || !client.BenchItems.TryGetValue(itemId, out var entry) || client.Playing is not { } character) return false;
        var source = (uint)client.BenchItems.Keys.ToList().IndexOf(itemId);
        var target = (uint)character.Items.Count(item => item.Equipped == 0);
        HandleBenchWindowRequest(client, new LootRequest(0x820E0036, client.BenchForge, character.Id, itemId) {
            SourceSlot = source, TargetSlot = target, UseTarget = useTarget,
            MoveData = Script2002.CorpsePickup(character.Id, client.BenchForge, itemId, source, target)
        });
        return true;
    }

    /// <summary>The recipes in the window, in its order (the tabs left out): @benchtake N counts these.</summary>
    internal static List<ulong> BenchRecipeItems(Connection client) => client.BenchItems.Where(p => p.Value.Code >= 0).Select(p => p.Key).ToList();

    /// <summary>Twice a second: a bench whose crafter has walked away from its forge closes.</summary>
    private void TickBenchWindows()
    {
        foreach (var client in _clients.Values.Where(c => c.BenchForge != 0).ToList())
            if (client.Playing is not { Health: > 0 } character || BenchForgeOf(client) is not { } forge || WorldPopulation.Distance(Position(character), forge.At) > ForgeReach)
                CloseCraftBench(client);
    }

    /// <summary>@bench [TAB]: opens the bench at the forge within reach.</summary>
    private bool HandleBenchCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || !words[0].Equals("@bench", StringComparison.OrdinalIgnoreCase)) return false;
        if (client.Playing is not { Health: > 0 } who || _world is null) return true;
        if (NearForge(who) is not { } forge)
        { client.Send(Script2002.Chat("Stand at a forge to use the crafting bench (a Communal Forge beside each town vendor, or the Crafting Hall of Arwic: @tp hall on a development world).")); return true; }
        if (client.Attacking || _world.Population.Actors.Values.Any(a => a.IsCreature && a.Health > 0 && a.Attacker == who.Id))
        { client.Send(Script2002.Chat("Leave combat before crafting.")); return true; }
        OpenCraftBench(client, forge, words.Length > 1 ? words[1] : null);
        return true;
    }
}
