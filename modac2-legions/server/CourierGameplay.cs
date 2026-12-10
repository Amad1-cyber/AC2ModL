using System.Text.Json;

namespace MODAC2.Server;

internal sealed record CourierPlan(uint Id, string Giver, string Receiver, string Title, string Text, string Parcel,
    uint Experience, uint After = 0, uint Level = 1, uint Reward = 0, string RewardName = "", string RewardText = "", int RewardXpBonus = 0);

internal sealed partial class GameServer
{
    private void ActivateCourierQuests()
    {
        if (_world is null || _world.Population.Glyphs.Template is null) return;
        var path = Path.Combine(AppContext.BaseDirectory, "content", "couriers.json");
        if (!File.Exists(path)) return;
        try
        {
            var plans = JsonSerializer.Deserialize<CourierPlan[]>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
            var count = 0;
            foreach (var plan in plans)
            {
                if (plan is null) { Log.Warn("Courier content contains an empty quest; left out."); continue; }
                var giver = _world.Population.Actors.Values.Where(a => a.IsNpc && NpcPopulation.Plain(a.Name).Equals(plan.Giver, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Id);
                var receiver = _world.Population.Actors.Values.Where(a => a.IsNpc && NpcPopulation.Plain(a.Name).Equals(plan.Receiver, StringComparison.OrdinalIgnoreCase)).MinBy(a => a.Id);
                if (plan.Id >> 24 != 0x4D || _world.Population.HuntQuests.Any(q => q.Id == plan.Id) || giver is null || receiver is null ||
                    WorldPopulation.NpcIdentity(giver) == WorldPopulation.NpcIdentity(receiver) || string.IsNullOrWhiteSpace(plan.Title) ||
                    string.IsNullOrWhiteSpace(plan.Text) || string.IsNullOrWhiteSpace(plan.Parcel) || plan.Experience is 0 or > 100000 || plan.Level is 0 or > 60 ||
                    plan.After != 0 && !_world.Population.HuntQuests.Any(q => q.Id == plan.After) ||
                    plan.Reward != 0 && !_world.Population.ItemTemplates.ContainsKey(plan.Reward))
                { Log.Warn($"Courier content: '{plan.Title}' has invalid rules or an unavailable giver, recipient, prerequisite or reward; left out."); continue; }
                _world.Population.HuntQuests.Add(new HuntQuest(plan.Id, WorldPopulation.NpcIdentity(giver), plan.Title, plan.Text,
                    1, plan.Level, plan.After, 0, 0, 0, plan.Experience, [], QuestGoal.Delivery, plan.Parcel,
                    RewardItem: plan.Reward, RewardName: plan.RewardName, RewardText: plan.RewardText, RewardXpBonus: Math.Clamp(plan.RewardXpBonus, 0, 10),
                    Once: true, Receiver: WorldPopulation.NpcIdentity(receiver), ReceiverName: receiver.Name, RequireCompleted: true));
                _huntGivers.Add(WorldPopulation.NpcIdentity(giver));
                if (giver.RebuiltNpc && giver.StoreOffers.Count == 0) giver.Description = "Has courier work for adventurers. Double-click to ask about it.";
                count++;
            }
            Log.Info($"Courier content: {count} authored delivery quests; parcels stay bound to their courier and chains require completion.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { Log.Warn($"Courier content could not be loaded: {ex.Message}"); }
    }

    private SavedItem NewCourierParcel(SavedCharacter who, HuntQuest quest)
    {
        var model = _world!.Population.Glyphs.Template!;
        return new SavedItem { Id = NextCharacterItemId(who), Entity = VaultGlyphs.GlyphEntity, Visual = model.Visual,
            Icon = model.Icon, Mask = 0, Name = quest.Item, Quest = quest.Id, Authored = true,
            Text = quest.Id >> 24 == 0x4D ? $"Deliver this parcel to {quest.ReceiverName}. Bound to the courier; it cannot be sold, traded or dropped."
                // A restored quest's errand (RestoredQuestGameplay.cs): carried to a place's own stone, shrine or obelisk.
                : $"For {quest.Title}: take it to the {quest.ReceiverName} and double-click the {quest.ReceiverName} there. Bound to you; it cannot be sold, traded or dropped." };
    }

    private bool HandleCourierCommand(Connection client, string text)
    {
        if (!text.Trim().Equals("@couriers", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } who || _world is null) return false;
        client.Send(Script2002.Chat("Kingsland's courier route: double-click each sender to accept its parcel, then the named recipient to deliver it. A sender with other work may need another double-click.", 8));
        foreach (var quest in _world.Population.HuntQuests.Where(q => q.Kind == QuestGoal.Delivery && q.Id >> 24 == 0x4D).OrderBy(q => q.Id))
        {
            var giver = _world.Population.Actors.Values.First(a => a.IsNpc && WorldPopulation.NpcIdentity(a) == quest.Npc);
            var state = who.HuntCompletions.ContainsKey(quest.Id) ? "complete" : who.ActiveHunts.ContainsKey(quest.Id) ? "carrying parcel" :
                WhyNot(who, quest, DateTimeOffset.UtcNow) is null ? "available" : "locked";
            client.Send(Script2002.Chat($"{quest.Title}: {giver.Name} -> {quest.ReceiverName} ({state}). Use @npcs NAME to find the sender or recipient.", 8));
        }
        return true;
    }

    private bool ReceiveCourierDelivery(Connection client, WorldActor npc)
    {
        var who = client.Playing!;
        var deliveries = _world!.Population.HuntQuests.Where(q => q.Kind == QuestGoal.Delivery && q.Receiver == WorldPopulation.NpcIdentity(npc) && who.ActiveHunts.ContainsKey(q.Id)).ToArray();
        if (deliveries.Length == 0) return false;
        foreach (var quest in deliveries)
        {
            if (!who.Items.Any(i => i.Quest == quest.Id && i.Equipped == 0))
            { client.Send(Script2002.Chat($"Bring {quest.Item} to {npc.Name}; ask the sender for a replacement if it is missing.", 8)); continue; }
            // HandIn consumes the parcel and records the reward with completion in the same saved state.
            if (!HandIn(client, who, quest, DateTimeOffset.UtcNow)) return true;
        }
        // A place that gives the next leg of a search (an obelisk to the next obelisk, RestoredQuestGameplay.cs) says so.
        var now = DateTimeOffset.UtcNow;
        var next = _world.Population.HuntQuests.Count(q => q.Npc == WorldPopulation.NpcIdentity(npc) && !who.ActiveHunts.ContainsKey(q.Id) && WhyNot(who, q, now) is null);
        if (next > 0) client.Send(Script2002.Chat($"{npc.Name} has more for you: double-click again.", 8));
        return true;
    }

    private void RemoveCourierParcels(Connection client, SavedCharacter who, uint quest)
    {
        foreach (var item in who.Items.Where(i => i.Quest == quest).ToArray())
        {
            who.Items.Remove(item);
            client.Send(Script2002.ItemRemoved(item.Id));
            client.Send(DestroyObject(item.Id, item.InstanceFor(who)));
        }
        RefreshPack(client, who);
    }
}
