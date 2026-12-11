using System.Text.Json;

namespace MODAC2.Server;

/// <summary>One of Kingsland's consumables (content/consumables.json).</summary>
internal sealed record ConsumablePlan(string Name, string Kind, uint Amount, float Seconds, float Cooldown, uint Price, uint Stock, string Text,
    string? Icon = null, bool Reward = false);

/// <summary>
/// Consumables (0.4.45, the 1.0.00 list's "native consumables, food/kits/potions and their effects"). The 2002 data names a
/// few potions but carries no working effects, so these are Kingsland's own, drawn as an item class already checked in the
/// 2002 client (an untested class once hung the game's loot window): the health potion where the data validates it, else the
/// Runic Talisman. Every vendor sells
/// them; double-clicking one uses it. Health and vigor draughts restore at once; a kit restores health out of combat; a
/// meal gives health and vigor every 2 seconds for a while, out of combat. Each kind has its own wait before the next.
/// </summary>
internal sealed partial class GameServer
{
    private const uint ConsumableOfferBase = 0x4F000100;
    private readonly Dictionary<string, ConsumablePlan> _consumables = new(StringComparer.Ordinal);

    /// <summary>
    /// Kingsland's own items' pack icons by name (0.4.71, your "starter items must have different icons each"): each consumable's
    /// (content/consumables.json "icon") and the cloth hat's. They are drawn as one checked item class (the health potion, else the
    /// Runic Talisman, which the Death Sigil is too), so without them all looked alike. Re-applied at every login (HydrateItems),
    /// since the definition's own icon is taken again then.
    /// </summary>
    private readonly Dictionary<string, uint> _ownIcons = new(StringComparer.Ordinal);

    /// <summary>An icon the installed data already draws for one of its items (so the game has the image), else 0.</summary>
    private uint KnownIcon(string? hex)
    {
        if (_world is null || string.IsNullOrWhiteSpace(hex)) return 0;
        try { var icon = Convert.ToUInt32(hex.Replace("0x", ""), 16); return _world.Population.ItemTemplates.Values.Any(t => t.Icon == icon) ? icon : 0; }
        catch (FormatException) { return 0; }
    }

    private void ActivateConsumables()
    {
        // Drawn as the game's health potion where the installed data validates it, else as the Runic Talisman (the item class the
        // Death Sigil and quest items use, checked in the 2002 client).
        if ((_world?.Population.HealthPotion ?? _world?.Population.QuestToken) is not { } potion)
        { Log.Info("Consumables: no checked item look is available, so none are sold."); return; }
        var path = Path.Combine(AppContext.BaseDirectory, "content", "consumables.json");
        if (!File.Exists(path)) return;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var plans = json.RootElement.GetProperty("items").Deserialize<ConsumablePlan[]>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            var index = 0u;
            foreach (var plan in plans)
            {
                if (plan is null || string.IsNullOrWhiteSpace(plan.Name) || plan.Kind is not ("health" or "vigor" or "kit" or "meal" or "drink") ||
                    plan.Amount is 0 || plan.Amount > 10000 || plan.Cooldown is < 0 or > 3600 || plan.Kind == "meal" && plan.Seconds is < 2 or > 600 ||
                    !plan.Reward && (plan.Price is 0 or > 1_000_000 || plan.Stock == 0) || plan.Price > 1_000_000 || _consumables.ContainsKey(plan.Name) || plan.Name == potion.Name)
                { Log.Warn($"Consumable '{plan?.Name}' has invalid rules; left out."); continue; }
                var offer = ConsumableOfferBase + index++;
                var own = KnownIcon(plan.Icon);
                if (plan.Icon is not null && own == 0) Log.Warn($"Consumable '{plan.Name}': icon {plan.Icon} is not an image this game's data draws; it keeps the shared one.");
                if (own != 0) _ownIcons[plan.Name] = own;
                _world!.Population.ItemTemplates[offer] = new SavedItem { Entity = potion.Entity, Visual = potion.Visual, Icon = own != 0 ? own : potion.Icon,
                    Implement = potion.Implement, Mask = 0, Hand = potion.Hand == 0 ? 1 : potion.Hand, Name = plan.Name, Authored = true, Text = plan.Text };
                // A reward ("reward": true: the Broth of Tanacha) is given by a quest and sold by nobody.
                if (!plan.Reward)
                    foreach (var vendor in _world.Population.Actors.Values.Where(a => a.StoreOffers.Count > 0))
                        vendor.StoreOffers.Add(new StoreOffer(offer, plan.Price, plan.Name, plan.Stock));
                _consumables[plan.Name] = plan;
            }
            Log.Info($"Consumables: {_consumables.Count} kinds ({string.Join(", ", _consumables.Keys)}), sold by every vendor; {_ownIcons.Count} with their own icon.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
        { Log.Warn($"Consumables could not be loaded: {ex.Message}"); }
    }

    private bool InCombat(Connection client, SavedCharacter character) =>
        client.Attacking || _world!.Population.Actors.Values.Any(a => a.IsCreature && a.Health > 0 && a.Attacker == character.Id);

    /// <summary>Uses one of Kingsland's consumables; false when the item is not one.</summary>
    private bool UseConsumable(Connection client, SavedCharacter character, SavedItem item)
    {
        if (!item.Authored || item.Equipped != 0 || !_consumables.TryGetValue(item.Name, out var plan)) return false;
        // One wait per kind: draughts of health, of vigor, kits and meals each have their own.
        var group = plan.Kind;
        if (client.ConsumableReadyAt.TryGetValue(group, out var ready) && Elapsed < ready)
        { client.Send(Script2002.Chat($"Wait {Math.Ceiling(ready - Elapsed):0} more second(s) before using another {(group is "meal" or "kit" ? group : group + " draught")}.")); return true; }
        if (plan.Kind is "kit" or "meal" && InCombat(client, character))
        { client.Send(Script2002.Chat($"You cannot use {plan.Name} while fighting.")); return true; }
        string said;
        switch (plan.Kind)
        {
            // The amounts are the game's own (content/consumables.json: 40, 100, 240 health): on Kingsland's curve at the
            // drinker's level (KingslandScale), so a draught stays worth the same share of health at every level.
            case "health" or "kit":
                var healed = Math.Min(KingslandScale.Health(plan.Amount, character.Level), character.HealthCap - Math.Min(character.Health, character.HealthCap));
                if (healed == 0) { client.Send(Script2002.Chat("Your health is already full.")); return true; }
                character.Health += healed; said = $"You recover {healed} health.";
                if (healed > 0) ShowPlayerDamage(client, character.Id, (int)healed); // floats "+N" over the drinker
                break;
            case "vigor":
                var restored = Math.Min(KingslandScale.Vigor(plan.Amount), character.VigorCap - Math.Min(character.Vigor, character.VigorCap));
                if (restored == 0) { client.Send(Script2002.Chat("Your vigor is already full.")); return true; }
                character.Vigor += restored; said = $"You recover {restored} vigor.";
                break;
            default: // meal
                client.MealUntil = Elapsed + plan.Seconds; client.MealAmount = plan.Amount;
                client.MealHealthCarry = client.MealVigorCarry = 0;
                // Told as the whole it comes to over the meal (a tick's share can be less than a point; what it leaves is carried).
                var ticks = Math.Max(1, Math.Floor(plan.Seconds / 2));
                said = $"You eat {plan.Name}: about {KingslandScale.Shown(plan.Amount * KingslandScale.Power(character.Level) * ticks)} health and " +
                       $"{KingslandScale.Shown(plan.Amount / KingslandScale.Divisor * ticks)} vigor over {plan.Seconds:0} seconds while you rest.";
                break;
        }
        client.ConsumableReadyAt[group] = Elapsed + plan.Cooldown;
        // The stack's new count on its own object, or the item out of the pack (RemoveUsedItem): no whole-pack reset (engine 1.0.9.234).
        if (item.Quantity > 1)
        {
            item.Quantity--;
            _characters.Save();
            RefreshCraftItem(client, item, true); // re-made with the next instance, so the game takes the new count
        }
        else
        {
            RemoveUsedItem(client, character, item);
            _characters.Save();
        }
        Script2002.SendVitals(client, character);
        client.Send(Script2002.Chat(said, 8));
        return true;
    }

    /// <summary>Every 2 seconds with regeneration: a meal's share, out of combat, until it is finished.</summary>
    private bool TickMeal(Connection client, SavedCharacter character, bool inCombat)
    {
        if (client.MealUntil <= 0) return false;
        if (Elapsed >= client.MealUntil) { client.MealUntil = 0; return false; }
        if (inCombat) return false;
        var before = (character.Health, character.Vigor);
        character.Health = Math.Min(character.HealthCap, character.Health + KingslandScale.Regain(ref client.MealHealthCarry, client.MealAmount, character.Level));
        character.Vigor = Math.Min(character.VigorCap, character.Vigor + KingslandScale.RegainVigor(ref client.MealVigorCarry, client.MealAmount));
        if (character.Health > before.Health) ShowPlayerDamage(client, character.Id, (int)(character.Health - before.Health));
        return before != (character.Health, character.Vigor);
    }
}
