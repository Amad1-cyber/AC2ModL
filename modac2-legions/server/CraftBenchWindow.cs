// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// The crafting bench window (0.4.91, your "create a GUI for crafting/selling/buying/trading": the shop was the first; this is crafting).
/// The 2002 game has a Craft tab of its own (the server fills it with every recipe the game has an object for), but it cannot show the
/// armoury's 631 recipes (Kingsland's own: the game has no Recipe object for them) and never showed what a character can make right now.
/// So a double-click on a forge (a Communal Forge, or the Crafting Hall's) opens a window in the game's square loot window, as a vendor's
/// stock does (<see cref="ShopWindowGameplay"/>):
/// <list type="bullet">
/// <item>the tabs are Weapons, Armour, Tailoring, Jewelry, Alchemy, Tools, Starter and, in Legions, All. Double-click a tab to open its recipes, or
/// double-click the open tab again to turn the page. Level 1 characters open on Starter when a starter recipe is available;</item>
/// <item>the remaining places show the open tab's recipes, with the ones the character can make now first,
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
    internal const int BenchWindowSize = 32, BenchTitleCount = 7, BenchRecipePlaces = BenchWindowSize - BenchTitleCount;
    private const int StarterBenchTab = BenchTitleCount - 1;
    private const int AllBenchTab = BenchTitleCount;
    private ulong _nextBenchItem = 0x8194000000000000UL;
    private ulong _nextRecipeBook = 0x8195000000000000UL;

    /// <summary>The window's vocation tabs and the starter recipes tab.</summary>
    internal static readonly (string Word, string Vocation)[] BenchTabs =
    [
        ("Weapons", "Weaponcraft"), ("Armour", "Armorcraft"), ("Tailoring", "Tailoring"),
        ("Jewelry", "Jewelcraft"), ("Alchemy", "Alchemy"), ("Tools", "Toolmaking"), ("Starter", ""), ("All", ""),
    ];

    /// <summary>The picture of each tab's place in the window, in the order of <see cref="BenchTabs"/> (icons the installed data draws).</summary>
    private static readonly string[] BenchTabIcons = ["0x41004430", "0x41000694", "0x410005B8", "0x41005478", "0x4100430C", "0x41001B15", "0x4100531E", "0x4100531E"];

    private int ActiveBenchTabs => _world?.Population.Crafting.AllRecipesKnown == true ? BenchTabs.Length : BenchTitleCount;
    private int ActiveBenchRecipePlaces => BenchWindowSize - ActiveBenchTabs;
    private int BenchPages(int count) => Math.Max(1, (count + ActiveBenchRecipePlaces - 1) / ActiveBenchRecipePlaces);

    /// <summary>One recipe of a tab: whether this character has everything for it in the pack now, and what is missing if not.</summary>
    private sealed record BenchRecipe(CraftRecipe Recipe, bool Ready, string Missing, SavedItem? Product);

    /// <summary>The recipes in a tab that are open to this character, with the ones they can make now first.</summary>
    private List<BenchRecipe> BenchRecipes(SavedCharacter who, int tab)
    {
        var catalog = _world!.Population.Crafting;
        var templates = _world.Population.ItemTemplates;
        var list = new List<BenchRecipe>();
        foreach (var recipe in catalog.Recipes.Values)
        {
            if ((tab == StarterBenchTab || !catalog.AllRecipesKnown) &&
                (recipe.Operation.Kind == CraftKind.Mine || !CraftCatalog.HasLevelAndCharges(who, recipe))) continue;
            var product = recipe.Products.Select(p => templates.GetValueOrDefault(p.Entity)).FirstOrDefault(t => t is not null);
            if (tab == StarterBenchTab && !catalog.IsStarterRecipe(recipe)) continue;
            if (tab < StarterBenchTab && VocationOf(recipe, product) != BenchTabs[tab].Vocation) continue;
            if (!RecipeOpen(catalog, who, recipe)) continue;
            list.Add(BenchReady(who, recipe, product));
        }
        return [.. list.OrderByDescending(r => r.Ready).ThenBy(r => r.Recipe.Level).ThenBy(r => r.Recipe.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Recipe.Id)];
    }

    private static BenchRecipe BenchReady(SavedCharacter who, CraftRecipe recipe, SavedItem? product)
    {
        if (recipe.Operation.Kind == CraftKind.Mine) return new(recipe, false, "use at a gathering site", product);
        if (CraftCatalog.RecipeRequirement(who, recipe) is { } requirement) return new(recipe, false, requirement, product);
        ulong retained = 0;
        if (recipe.Operation.KeepsFirstIngredient && recipe.Ingredients.Length > 0)
        {
            var target = who.Items.FirstOrDefault(i => recipe.Ingredients[0].Accepts(i));
            if (target is null) return new(recipe, false, $"needs 1 {recipe.Ingredients[0].Description} to work on", product);
            retained = target.Id;
        }
        var plan = CraftCatalog.Plan(who, recipe, out var missing, null, retained);
        if (plan is null) return new(recipe, false, $"needs {missing}", product);
        if (who.Gold < recipe.Gold) return new(recipe, false, $"needs {recipe.Gold - who.Gold} more gold", product);
        return new(recipe, true, "", product);
    }

    /// <summary>A recipe's place in the window: its name and level, what it takes, and whether it can be made now (kept short: the window's names are one line).</summary>
    private static string BenchLabel(BenchRecipe row, bool starter)
    {
        var recipe = row.Recipe;
        var needs = recipe.Ingredients.Length == 0 ? "no ingredients" : string.Join(", ", recipe.Ingredients.Select(i => $"{i.Amount} {i.Description}"));
        var gold = recipe.Gold > 0 ? $"; {recipe.Gold} gold" : "";
        var state = row.Ready ? "READY" : row.Missing;
        var name = starter && row.Product is { } product ? product.Name : recipe.Name;
        var label = $"{name} (L{recipe.Level}): {needs}{gold} - {state}";
        if (label.Length <= 118) return label;
        var head = $"{name} (L{recipe.Level}): ";
        var tail = $"{gold} - {state}";
        var room = Math.Max(8, 118 - head.Length - tail.Length - 3);
        return head + (needs.Length > room ? needs[..room] + "..." : needs) + tail;
    }

    private void OpenRecipeBook(Connection client, int page = 1)
    {
        if (_world?.Population.Crafting.AllRecipesKnown != true || !client.SceneReady ||
            client.Playing is not { Health: > 0 } who) return;
        CloseCraftBench(client, tell: false);
        CloseShopWindow(client, tell: false);
        if (client.OpenLoot != 0)
            client.Send(Script2002.ClosedLoot(client.OpenLoot));

        // The loot UI needs a chest-class container. This one belongs to the current client and closes on travel.
        var position = Position(who);
        var at = position with { X = position.X + 1 };
        var book = new WorldActor
        {
            Id = _nextRecipeBook++, Name = "Legions Recipe Book", At = at, SpawnAt = at,
            Entity = ForgeContainerEntity, Visual = TierChestVisual, Type = ChestType, Scale = 0.2f
        };
        client.RecipeBook = book;
        client.BenchForge = book.Id;
        client.BenchTab = AllBenchTab;
        client.BenchPage = page - 1;
        client.Visible.Add(book.Id);
        client.SceneLifetimes.Track(book.Id);
        client.Send(book.Create());
        ShowCraftBench(client, book);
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
            chosen = Array.FindIndex(BenchTabs, 0, ActiveBenchTabs,
                t => t.Word.Equals(tab, StringComparison.OrdinalIgnoreCase));
        if (chosen < 0 && tab is { Length: > 0 })
            chosen = Array.FindIndex(BenchTabs, 0, ActiveBenchTabs,
                t => t.Word.StartsWith(tab, StringComparison.OrdinalIgnoreCase) || t.Vocation.StartsWith(tab, StringComparison.OrdinalIgnoreCase));
        if (chosen < 0 && who.Level == 1 && BenchRecipes(who, StarterBenchTab).Count > 0)
            chosen = StarterBenchTab;
        if (chosen < 0)
        {
            // The first tab with something to make now (else Weapons).
            chosen = 0;
            for (var t = 0; t < BenchTitleCount; t++)
                if (BenchRecipes(who, t).Any(r => r.Ready)) { chosen = t; break; }
        }
        client.BenchTab = chosen;
        ShowCraftBench(client, forge);
        client.Send(Script2002.Chat($"{forge.Name}: double-click a recipe to craft it, a tab to open it (the open tab again turns its page). Ready ones have everything in your pack; the rest say what is missing.", 8));
    }

    /// <summary>The window as it is now: every place sent, then the window announced.</summary>
    private void ShowCraftBench(Connection client, WorldActor forge)
    {
        var who = client.Playing!;
        if (client.RecipeBook is not null && client.OpenLoot == forge.Id)
            client.Send(Script2002.ClosedLoot(forge.Id));
        foreach (var old in client.BenchItems.Keys) client.Send(DestroyObject(old));
        client.BenchItems.Clear();
        var byTab = new Dictionary<int, List<BenchRecipe>>();
        for (var t = 0; t < ActiveBenchTabs; t++) byTab[t] = BenchRecipes(who, t);
        var rows = byTab[client.BenchTab];
        var pages = BenchPages(rows.Count);
        client.BenchPage = Math.Clamp(client.BenchPage, 0, pages - 1);
        var shownRows = rows.Skip(client.BenchPage * ActiveBenchRecipePlaces).Take(ActiveBenchRecipePlaces);
        var fallback = _world!.Population.ItemTemplates.GetValueOrDefault(ShopTitleDefinition) ?? _world.Population.ItemTemplates.Values.First();
        for (var t = 0; t < ActiveBenchTabs; t++)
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
            shown.TakeDefinitionFrom(model); shown.Authored = true; shown.NativeName = null; shown.Name = BenchLabel(row, client.BenchTab == StarterBenchTab); shown.Quantity = 1;
            client.BenchItems[shown.Id] = ((int)row.Recipe.Id, shown);
            client.Send(Script2002.CorpseItem(forge, shown));
        }
        if (client.RecipeBook is null) client.Send(Script2002.OpenedLoot(forge.Id, client.BenchItems.Keys));
        else client.RecipeBookOpenAt = Elapsed + 0.75f;
    }

    /// <summary>The forge whose bench is open to this client, if it is still in reach; else null.</summary>
    private WorldActor? BenchForgeOf(Connection client) =>
        client.RecipeBook ?? (client.BenchForge != 0 && client.Visible.Contains(client.BenchForge) &&
            _world?.Population.Actors.TryGetValue(client.BenchForge, out var forge) == true ? forge : null);

    /// <summary>Closes the window: its places go (while the forge is still in view), then the window.</summary>
    private void CloseCraftBench(Connection client, bool tell = true)
    {
        if (client.BenchForge == 0) return;
        var forge = client.BenchForge;
        var book = client.RecipeBook;
        if (book is not null || client.Visible.Contains(forge))
        {
            foreach (var id in client.BenchItems.Keys) client.Send(DestroyObject(id));
            client.Send(Script2002.ClosedLoot(forge));
            if (book is not null)
            {
                client.Send(DestroyObject(book.Id, book.Instance));
                client.Visible.Remove(book.Id);
            }
        }
        client.BenchItems.Clear();
        client.BenchForge = 0;
        client.RecipeBook = null;
        client.RecipeBookOpenAt = 0;
        if (tell) client.Send(Script2002.Chat(book is null ? "The crafting bench is closed." : "The recipe book is closed.", 8));
    }

    /// <summary>What a place in the window says when it is examined or double-clicked: its lines.</summary>
    private List<string> BenchLines(Connection client, int code)
    {
        var who = client.Playing!;
        if (code < 0)
        {
            var t = -1 - code;
            var rows = BenchRecipes(who, t);
            var tabLevel = VocationLevel(who.VocationXp.GetValueOrDefault(BenchTabs[t].Vocation));
            var pages = BenchPages(rows.Count);
            var title = t >= StarterBenchTab ? BenchTabs[t].Word : $"{BenchTabs[t].Word} ({BenchTabs[t].Vocation} {tabLevel})";
            return [$"{title}: {rows.Count} {(t == AllBenchTab ? "enabled recipes" : $"recipes open to you at level {who.Level}")}, {rows.Count(r => r.Ready)} ready now" +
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
        lines.Add(ready.Ready ? "You can make it now." : $"Unavailable here ({ready.Missing}).");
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
            if (t < 0 || t >= ActiveBenchTabs) return true;
            var rows = BenchRecipes(who, t);
            var pages = BenchPages(rows.Count);
            var turned = t == client.BenchTab; // the open tab again: its next page
            if (turned) client.BenchPage = (client.BenchPage + 1) % pages;
            else { client.BenchTab = t; client.BenchPage = 0; }
            ShowCraftBench(client, forge);
            client.Send(Script2002.Chat(rows.Count == 0
                ? $"{BenchTabs[t].Word}: no recipes are available to you at level {who.Level}."
                : $"{BenchTabs[t].Word}: {rows.Count} {(t == AllBenchTab ? "enabled recipes" : "recipes open to you")}, {rows.Count(r => r.Ready)} ready now" + (pages > 1 ? $"; page {client.BenchPage + 1} of {pages}." : "."), 8));
            return true;
        }
        if (_world!.Population.Crafting.Recipes.GetValueOrDefault((uint)code) is not { } recipe)
        { client.Send(Script2002.Chat("That recipe is no longer available.", 8)); ShowCraftBench(client, forge); return true; }
        if (client.RecipeBook is not null)
        {
            foreach (var line in BenchLines(client, code)) client.Send(Script2002.Chat(line, 8));
            return true;
        }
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
            MoveData = Script2002.CorpsePickup(character.Id, client.BenchForge, itemId, source, target, client.LegionsClient)
        });
        return true;
    }

    /// <summary>The recipes in the window, in its order (the tabs left out): @benchtake N counts these.</summary>
    internal static List<ulong> BenchRecipeItems(Connection client) => client.BenchItems.Where(p => p.Value.Code >= 0).Select(p => p.Key).ToList();

    /// <summary>Twice a second: a bench whose crafter has walked away from its forge closes.</summary>
    private void TickBenchWindows()
    {
        foreach (var client in _clients.Values.Where(c => c.BenchForge != 0).ToList())
        {
            if (client.Playing is not { Health: > 0 } character || BenchForgeOf(client) is not { } forge || WorldPopulation.Distance(Position(character), forge.At) > ForgeReach)
                CloseCraftBench(client);
            else if (client.RecipeBookOpenAt > 0 && client.RecipeBookOpenAt <= Elapsed && client.OutstandingPackets == 0)
            {
                client.RecipeBookOpenAt = 0;
                client.Send(Script2002.OpenedLoot(forge.Id, client.BenchItems.Keys));
            }
        }
    }

    /// <summary>@bench [TAB]: opens the bench at the forge within reach.</summary>
    private bool HandleBenchCommand(Connection client, string text)
    {
        var words = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length > 0 && words[0].Equals("@recipebook", StringComparison.OrdinalIgnoreCase) &&
            _world?.Population.Crafting.AllRecipesKnown == true)
        {
            if (words.Length == 1) OpenRecipeBook(client);
            else if (int.TryParse(words[1], out var page) && page > 0) OpenRecipeBook(client, page);
            else client.Send(Script2002.Chat("Use @recipebook [PAGE] to browse or @recipes NAME to search.", 8));
            return true;
        }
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
