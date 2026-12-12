// SPDX-License-Identifier: AGPL-3.0-only
// Hunt quest rules are authored from the bundled reference content; see the README caveat.
namespace MODAC2.Server;

/// <summary>
/// Quests from people. Double-clicking someone with work does one thing at a time (0.4.34, your "double click again on an
/// NPC, then the other quest is added if there's more than 1"): it hands in the quests of theirs you have finished; otherwise
/// it gives the next of their quests you may take (the first double-click quest 1, the next quest 2, …); once you have them
/// all, it says how far along each is. Up to <see cref="MaxActiveQuests"/> quests at once, from anyone.
/// Kinds (<see cref="QuestGoal"/>): defeat creatures (a hunt), collect quest items their corpses hold for you, defeat a
/// dungeon's warden, or open a vault. Rewards: experience, and an item for some. Storyline quests are offered from their
/// chapter on, kingdom quests only to a kingdom's members, and a chain's next quest once the one before is under way.
/// <c>@quests</c> lists the quests you are on and how far along each is; <c>@quests abandon NAME</c> gives one up.
/// </summary>
internal sealed partial class GameServer
{
    private const int PackRoom = Backpack.Capacity; // 250 since 0.4.69 (it stayed 42 until 0.4.72: parcels, rewards and taking things off were refused past 42)

    /// <summary>How many quests a character can be on at once.</summary>
    internal const int MaxActiveQuests = 12;

    private bool UseHuntNpc(Connection client, WorldActor npc)
    {
        if (_world is null || client.Playing is not { } character) return false;
        var now = DateTimeOffset.UtcNow;
        ExpireQuests(client, character, now);
        if (!npc.CraftPerson && ReceiveCourierDelivery(client, npc)) return true;
        // In the order the world lists them: Kingsland's own work first, then the monthly updates', then the game's own quests.
        var offered = _world.Population.HuntQuests.Where(quest => quest.From(npc)).ToArray();
        if (offered.Length == 0) return false;

        // 1. The quests of theirs you have finished are handed in, each with its reward.
        var mine = offered.Where(quest => character.ActiveHunts.ContainsKey(quest.Id)).ToArray();
        var handedIn = false;
        foreach (var finished in mine.Where(quest => Progress(character, quest, character.ActiveHunts[quest.Id]) >= quest.Goal))
        {
            if (!HandIn(client, character, finished, now)) return true; // no room for its reward: said so
            ShareExcavationHandIn(client, npc, finished, now); // the fellows beside them share the Old Cragstone Excavation (CragstoneExcavation.cs)
            if (finished.Kind == QuestGoal.Escort) FinishEscort(npc); // the giver goes home (EscortGameplay.cs)
            handedIn = true;
        }
        if (handedIn) return true;

        // A bound parcel survives death and cannot be traded/dropped. Repair older or
        // manually edited saves without opening a second active copy of the quest.
        if (mine.FirstOrDefault(q => q.Kind == QuestGoal.Delivery && !character.Items.Any(i => i.Quest == q.Id)) is { } missing)
        {
            if (character.Items.Count(i => i.Equipped == 0) >= PackRoom) { client.Send(Script2002.Chat("Make room in your backpack for the replacement parcel.")); return true; }
            var replacement = NewCourierParcel(character, missing); character.Items.Add(replacement); _characters.Save();
            client.Send(Script2002.Item(character, replacement)); RefreshPack(client, character);
            client.Send(Script2002.Chat($"A replacement {missing.Item} is in your backpack. Deliver it to {missing.ReceiverName}.", 8)); return true;
        }

        // 2. Otherwise each double-click gives the next quest they have for you.
        bool Open(HuntQuest quest) => !character.ActiveHunts.ContainsKey(quest.Id) && WhyNot(character, quest, now) is null;
        // A chain's next quest comes before another family's first: a person who sends you on (Matto of the Olvidan farm, in three of the wiki's errands) gives the leg you have earned,
        // not the start of another quest of theirs. (The sort is stable: within each kind the world's order stands.)
        if (offered.Where(Open).OrderBy(quest => quest.Prerequisite == 0 ? 1 : 0).FirstOrDefault() is { } next)
        {
            if (character.ActiveHunts.Count >= MaxActiveQuests)
            {
                client.Send(Script2002.Chat($"You are on {MaxActiveQuests} quests already: finish one, or give one up with @quests abandon NAME."));
                return true;
            }
            // One escort at a time per giver (EscortGameplay.cs).
            if (next.Kind == QuestGoal.Escort && _escorts.TryGetValue(npc.Id, out var busy) && busy.CharacterId != character.Id)
            { client.Send(Script2002.Chat($"{npc.Name} is already on the road with someone. Come back later.")); return true; }
            SavedItem? parcel = null;
            if (next.Kind == QuestGoal.Delivery)
            {
                if (character.Items.Count(i => i.Equipped == 0) >= PackRoom || _world.Population.QuestToken is null)
                { client.Send(Script2002.Chat("Make room in your backpack before accepting the courier parcel.")); return true; }
                parcel = NewCourierParcel(character, next); character.Items.Add(parcel);
            }
            character.ActiveHunts[next.Id] = new ActiveHunt { StartedAt = now };
            UpdateJournal(client, next, 0x10000000);
            _characters.Save();
            if (parcel is not null) { client.Send(Script2002.Item(character, parcel)); RefreshPack(client, character); }
            client.Send(Script2002.Chat($"{(next.Kind == QuestGoal.Kill ? "Hunt" : "Quest")} accepted: {next.Title}. {next.Text}", 8));
            Speak(client, character, $"{npc.Name}:\n{next.Text}\n\n{(next.Kind == QuestGoal.Kill ? "Hunt" : "Quest")} accepted: {next.Title}.");
            QuestEffect(client, character, QuestBestowEffect);
            ExcavationGiven(client, next); // the Warder of Cragstone's own words (CragstoneExcavation.cs)
            if (next.Kind == QuestGoal.Escort) StartEscort(client, character, next, npc);
            // (Counted again: a chain's next quest has just opened.)
            var more = offered.Count(Open);
            if (more > 0 && character.ActiveHunts.Count < MaxActiveQuests)
                client.Send(Script2002.Chat($"{npc.Name} has {(more == 1 ? "another quest" : $"{more} more quests")} for you: double-click again.", 8));
            return true;
        }

        // 3. Nothing more to give: how far along their quests are, or why none can be taken yet.
        var later = offered.Where(quest => !character.ActiveHunts.ContainsKey(quest.Id)).Select(quest => WhyNot(character, quest, now)).FirstOrDefault(reason => reason is not null);
        if (mine.Length > 0)
        {
            foreach (var active in mine)
            {
                client.Send(Script2002.Chat($"{active.Title}: {ObjectiveOf(character, active, Progress(character, active, character.ActiveHunts[active.Id]))}.", 8));
                ExcavationReport(client, character, active); // the Warder of Cragstone's words for the step reached
            }
            // An escort taken but not walking (the giver was lost, or the player left the world): speaking to the giver sets out again.
            foreach (var walk in mine.Where(q => q.Kind == QuestGoal.Escort && Progress(character, q, character.ActiveHunts[q.Id]) < q.Goal && !Escorting(character, npc)))
                StartEscort(client, character, walk, npc);
            if (later is not null) client.Send(Script2002.Chat($"More work later: {later}", 8));
            return true;
        }
        // A resident or trader whose courier leg is still locked keeps its usual dialogue/shop.
        if (offered.All(q => q.Kind == QuestGoal.Delivery)) return false;
        if (ExcavationResting(client, character, npc, now)) { } // the Warder of Cragstone's own words while the excavation waits
        else if (_npcLife.GiverNotReady.Length > 0)
            client.Send(Script2002.Chat($"{npc.Name} says, \"{NpcLifeContent.Fill(_npcLife.GiverNotReady[Random.Shared.Next(_npcLife.GiverNotReady.Length)], character.Name, npc.Name, TownOf(npc.At))}\"", 0x10));
        client.Send(Script2002.Chat(later ?? "There are no available hunts here."));
        return npc.StoreOffers.Count == 0;
    }

    /// <summary>Quests past their time limit end, wherever they came from; quests this world no longer has are dropped.</summary>
    private void ExpireQuests(Connection client, SavedCharacter character, DateTimeOffset now)
    {
        foreach (var (id, progress) in character.ActiveHunts.ToArray())
        {
            var active = _world?.Population.HuntQuests.FirstOrDefault(quest => quest.Id == id);
            if (active is not null && (active.LimitSeconds == 0 || now - progress.StartedAt < TimeSpan.FromSeconds(active.LimitSeconds))) continue;
            character.ActiveHunts.Remove(id);
            character.QuestJournal.Remove(id);
            if (active?.Kind == QuestGoal.Delivery || id >> 24 == 0x4D) RemoveCourierParcels(client, character, id);
            if (active is not null) UpdateJournal(client, active, 0x40000000);
            _characters.Save();
            if (active is not null) client.Send(Script2002.Chat($"The time for {active.Title} has expired."));
        }
    }

    /// <summary>
    /// A finished quest handed in: its quest items go to the giver, then the experience and any item reward. False (and said)
    /// when the pack has no room for the reward; the quest stays finished for later.
    /// </summary>
    private bool HandIn(Connection client, SavedCharacter character, HuntQuest quest, DateTimeOffset now)
    {
        var reward = quest.RewardItem != 0 && _world!.Population.ItemTemplates.TryGetValue(quest.RewardItem, out var template) ? template : null;
        var freed = quest.Kind is QuestGoal.Collect or QuestGoal.Delivery ? (int)quest.Goal : 0;
        var consumable = quest.RewardConsumable.Length > 0 ? ConsumableTemplate(quest.RewardConsumable) : null;
        var rewardSlots = (reward is null ? 0 : 1) + (consumable is null ? 0 : 1) + quest.RewardGlyphs.Length;
        if (rewardSlots > 0 && character.Items.Count(i => i.Equipped == 0) - freed + rewardSlots > PackRoom)
        {
            client.Send(Script2002.Chat("Your backpack is full: make room for your reward, then speak to me again."));
            return false;
        }
        if (quest.Kind is QuestGoal.Collect or QuestGoal.Delivery) TakeQuestItems(client, character, quest);
        character.ActiveHunts.Remove(quest.Id);
        character.HuntCompletions[quest.Id] = now;
        UpdateJournal(client, quest, 0x30000000);
        var experience = HuntReward(quest, character);
        var given = new List<string>();
        if (reward is not null) given.Add(GiveItem(client, character, reward, quest).Name);
        if (consumable is not null) given.Add(GiveItem(client, character, consumable).Name);
        foreach (var vault in quest.RewardGlyphs)
        {
            var glyph = _world!.Population.Glyphs.Make(vault, NextCharacterItemId(character));
            character.Items.Add(glyph);
            client.Send(Script2002.Item(character, glyph));
            given.Add(glyph.Name);
        }
        if (quest.RewardGlyphs.Length > 0) RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
        var rewards = string.Join(", ", given);
        // Persist the reward, pass-up, story progress and Kingdom Points in one save.
        experience = AwardExperience(client, character, experience, save: false);
        client.Send(Script2002.Chat($"{(quest.Kind == QuestGoal.Kill ? "Hunt" : "Quest")} complete: {quest.Title}. You receive {experience} experience" +
                                    (given.Count == 0 ? "." : $" and {rewards}."), 8));
        Speak(client, character, $"{quest.Title}: complete.\n\nYou receive {experience} experience{(given.Count == 0 ? "." : $" and {rewards}.")}");
        QuestEffect(client, character, QuestCompleteEffect);
        ExcavationHandedIn(client, character, quest); // the Warder of Cragstone's words and blessing (CragstoneExcavation.cs)
        StoryPartDone(client, character, quest);
        AwardKingdomPoints(client, character, KingdomContent.Quest, "a quest done"); // KingdomGameplay.cs
        _characters.Save();
        Log.Info($"{character.Name} completed '{quest.Title}' ({experience} experience{(given.Count == 0 ? "" : $", {rewards}")}).");
        return true;
    }

    /// <summary>Null when the character may take the quest now, else what stands in the way.</summary>
    private string? WhyNot(SavedCharacter character, HuntQuest quest, DateTimeOffset now)
    {
        if (character.Level < PlayerProgression.Reachable(quest.Level)) return $"{quest.Title} requires level {PlayerProgression.Reachable(quest.Level)}.";
        // A chain's next quest opens once the one before it is under way (or done): the giver's next double-click gives it.
        if (quest.Prerequisite != 0 && !character.HuntCompletions.ContainsKey(quest.Prerequisite) &&
            (quest.RequireCompleted || !character.ActiveHunts.ContainsKey(quest.Prerequisite)))
            return $"{quest.Title} comes after {_world?.Population.HuntQuests.FirstOrDefault(q => q.Id == quest.Prerequisite)?.Title ?? "the hunt before it"}.";
        if (quest.Chapter > 0 && (Events.Current(DateOnly.FromDateTime(LiveWorld.Now))?.Number ?? 0) < quest.Chapter)
            return $"{quest.Title} belongs to a later chapter of the story.";
        if (quest.Kingdom.Length > 0)
        {
            if (character.Kingdom.Length == 0) return $"{quest.Title} is for those who have pledged to a kingdom (@kingdom).";
            if (!quest.Kingdom.Equals("any", StringComparison.OrdinalIgnoreCase) && !quest.Kingdom.Equals(character.Kingdom, StringComparison.OrdinalIgnoreCase))
                return $"{quest.Title} is for the {quest.Kingdom}.";
        }
        // A quest done before comes round again after its repeat time (none: at once).
        if (quest.Once && character.HuntCompletions.ContainsKey(quest.Id)) return $"You have done {quest.Title}; it is given once.";
        if (character.HuntCompletions.TryGetValue(quest.Id, out var last) && quest.RepeatSeconds > 0 && now - last < TimeSpan.FromSeconds(quest.RepeatSeconds))
            return $"You can repeat {quest.Title} in {Math.Max(1, (int)Math.Ceiling((quest.RepeatSeconds - (now - last).TotalSeconds) / 60))} minute(s).";
        return null;
    }

    /// <summary>How far along a quest is: kills, quest items in the pack, or the warden (1 once defeated).</summary>
    private static uint Progress(SavedCharacter character, HuntQuest quest, ActiveHunt progress) => quest.Kind switch
    {
        QuestGoal.Collect => (uint)character.Items.Count(i => i.Quest == quest.Id && i.Equipped == 0),
        // A story's parts handed in since the story was taken (each counted once, however often it is done).
        QuestGoal.Story => (uint)Math.Min(quest.Goal, quest.Parts.Count(part => character.HuntCompletions.TryGetValue(part, out var at) && at >= progress.StartedAt)),
        _ => progress.Kills
    };

    private static string Objective(HuntQuest quest, uint done) => quest.Kind switch
    {
        QuestGoal.Collect => $"{done}/{quest.Goal} {(quest.Goal == 1 ? quest.Item : WorldEventsContent.Plural(quest.Item))} collected",
        QuestGoal.Warden => done >= quest.Goal ? $"the warden of {quest.Dungeon} is defeated" : $"the warden of {quest.Dungeon} still stands",
        QuestGoal.Vault => done >= quest.Goal ? "the vault is open and its secret seen" : $"open the vault's portal with {VaultGlyphs.WithArticle(quest.Dungeon)} and find its shard",
        QuestGoal.Delivery => done >= quest.Goal ? $"delivered to {quest.ReceiverName}" : $"deliver {quest.Item} to {quest.ReceiverName}",
        QuestGoal.Escort => done >= quest.Goal ? $"safely at {quest.DestinationName}" : $"walk to {quest.DestinationName}, with your companion close behind",
        QuestGoal.Story => $"{done}/{quest.Goal} parts of the story done",
        _ => $"{done}/{quest.Goal} creatures defeated"
    };

    private void RecordHuntKill(Connection client, SavedCharacter character, WorldActor creature)
    {
        foreach (var (id, progress) in character.ActiveHunts.ToArray())
        {
            var quest = _world?.Population.HuntQuests.FirstOrDefault(candidate => candidate.Id == id);
            if (quest is null) continue;
            if (quest.LimitSeconds > 0 && DateTimeOffset.UtcNow - progress.StartedAt >= TimeSpan.FromSeconds(quest.LimitSeconds))
            {
                character.ActiveHunts.Remove(id);
                client.Send(Script2002.Chat($"The time for {quest.Title} has expired."));
                _characters.Save();
                continue;
            }
            switch (quest.Kind)
            {
                case QuestGoal.Kill when progress.Kills < quest.Goal && quest.Targets.Contains(creature.Entity):
                    progress.Kills++;
                    UpdateJournal(client, quest);
                    client.Send(Script2002.Chat($"{quest.Title}: {progress.Kills}/{quest.Goal} creatures defeated.", 8));
                    QuestEffect(client, character, QuestAdvanceEffect);
                    _characters.Save();
                    break;
                case QuestGoal.Warden when progress.Kills < quest.Goal &&
                                           creature.WardenOf?.Equals(quest.Dungeon, StringComparison.OrdinalIgnoreCase) == true:
                    progress.Kills = quest.Goal;
                    UpdateJournal(client, quest);
                    client.Send(Script2002.Chat($"{quest.Title}: the warden of {quest.Dungeon} is defeated. Return to the one who sent you.", 8));
                    _characters.Save();
                    break;
            }
        }
    }

    /// <summary>
    /// A collect quest's item on the corpse of one of its creatures, for the one on the quest (after the corpse's own loot is
    /// made, which replaces whatever was there). True when one was put there.
    /// </summary>
    private bool DropQuestItem(Connection client, SavedCharacter owner, WorldActor creature)
    {
        if (_world?.Population.QuestToken is not { } model) return false;
        foreach (var id in owner.ActiveHunts.Keys)
        {
            var quest = _world.Population.HuntQuests.FirstOrDefault(candidate => candidate.Id == id);
            if (quest is not { Kind: QuestGoal.Collect } || !quest.Targets.Contains(creature.Entity)) continue;
            var pending = _corpseLoot.TryGetValue(creature.Id, out var loot) && loot.Owner == owner.Id ? loot.Items.Count(i => i.Quest == quest.Id) : 0;
            if (Progress(owner, quest, owner.ActiveHunts[id]) + pending >= quest.Goal || Random.Shared.NextDouble() >= quest.Chance) continue;
            // The game's own item when the quest names one (Shear Beetle Flesh: its model, icon and name), else a token with the item's name.
            var item = quest.ItemEntity != 0 && _world.Population.ItemTemplates.TryGetValue(quest.ItemEntity, out var real)
                ? new SavedItem
                {
                    Id = 0x8191000000000000UL | (++_nextCorpseItem & 0x0000FFFFFFFFFFFFUL), Entity = real.Entity, Visual = real.Visual, Icon = real.Icon,
                    Mask = real.Mask, Hand = real.Hand == 0 ? 1 : real.Hand, Name = real.Name, NativeName = real.NativeName, Quest = quest.Id
                }
                : new SavedItem
                {
                    Id = 0x8191000000000000UL | (++_nextCorpseItem & 0x0000FFFFFFFFFFFFUL), Entity = VaultGlyphs.GlyphEntity,
                    Visual = model.Visual, Icon = NamedIcon(quest.Item) is var named and not 0 ? named : model.Icon, Mask = 0, Hand = 1, Name = quest.Item,
                    Quest = quest.Id, Authored = true // its picture by what it is (1.0.1: Mandible, Roasted Meat, Obelisk Rubbing), else the talisman
                };
            if (_corpseLoot.TryGetValue(creature.Id, out var existing) && existing.Owner == owner.Id) existing.Items.Add(item);
            else _corpseLoot[creature.Id] = new PendingCorpseLoot(owner.Id, [item]);
            client.Send(Script2002.Chat($"{quest.Title}: {VaultGlyphs.WithArticle(quest.Item)} lies on its corpse.", 8));
            return true;
        }
        return false;
    }

    /// <summary>The giver takes the collected quest items (as many as the quest asks for).</summary>
    private void TakeQuestItems(Connection client, SavedCharacter character, HuntQuest quest)
    {
        foreach (var item in character.Items.Where(i => i.Quest == quest.Id && i.Equipped == 0).Take((int)quest.Goal).ToList())
        {
            character.Items.Remove(item);
            client.Send(DestroyObject(item.Id, item.InstanceFor(character)));
        }
        RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
    }

    /// <summary>A copy of an installed item definition into the pack (a quest's reward), as loot is made.</summary>
    private SavedItem GiveItem(Connection client, SavedCharacter character, SavedItem template, HuntQuest? from = null)
    {
        var item = new SavedItem
        {
            Id = NextCharacterItemId(character), Entity = template.Entity, Visual = template.Visual,
            Implement = template.Implement, Mask = template.Mask, Hand = template.Hand, Name = template.Name
        };
        item.TakeDefinitionFrom(template);
        // A quest's own reward (Mijeeko's Hollow Crown): its name, words, defense and experience bonus, on the base item.
        if (from is { RewardName.Length: > 0 })
        {
            item.Authored = true; item.Name = from.RewardName; item.NativeName = null; item.Text = from.RewardText;
            item.ArmourOverride = from.RewardArmour; item.ExperienceBonus = from.RewardXpBonus;
            // A quest's own piece given once (the Hollow Crown) is attuned to whoever earned it (0.4.52).
            item.Bonded = from.Once;
        }
        // One of content/consumables.json's own (the Broth of Tanacha): it is used by its name and says its own words.
        else if (template.Authored) { item.Authored = true; item.Text = template.Text; }
        character.Items.Add(item);
        client.Send(Script2002.Item(character, item));
        RefreshPack(client, character); // only the pack changed: its contents list, not the whole session start (that crashed the Legions game at +0x30A3F on its next scene, build 239)
        return item;
    }

    /// <summary>
    /// <c>@quests</c>: the quests you are on, how far along each is, and who gave it; <c>@quests abandon NAME</c> gives one up;
    /// <c>@quests retail [WORD]</c> lists the game's own quests in play and who offers each.
    /// </summary>
    private bool HandleQuestCommand(Connection client, string text)
    {
        if (HandleCourierCommand(client, text)) return true;
        if (HandleRestoredQuestCommand(client, text)) return true; // @culling, @stories (RestoredQuestGameplay.cs)
        if (text.Trim().Equals("@journal", StringComparison.OrdinalIgnoreCase) && client.Playing is not null)
        { TellJournal(client); return true; }
        // @quests retail [WORD]: Asheron's Call 2's own quests in play (RetailQuestGameplay.cs) and who offers each.
        var command = text.Trim();
        if (command.StartsWith("@quests retail", StringComparison.OrdinalIgnoreCase) && client.Playing is not null && _world is not null)
        {
            var word = command.Length > 14 ? command[14..].Trim() : "";
            var retail = _world.Population.RetailQuests.Select(r => r.Id).ToHashSet();
            var offered = _world.Population.HuntQuests.Where(q => retail.Contains(q.Id) &&
                (word.Length == 0 || q.Title.Contains(word, StringComparison.OrdinalIgnoreCase) || q.Text.Contains(word, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(q => q.Level).ThenBy(q => q.Title).ToList();
            client.Send(Script2002.Chat($"Asheron's Call 2's own quests in Kingsland: {offered.Count}{(word.Length > 0 ? $" like \"{word}\"" : "")} " +
                $"(of {_world.Population.RetailQuests.Count} in the game's data). Double-click the one who offers it:", 8));
            foreach (var quest in offered.Take(12))
            {
                // One that stands in a town first (a giver can be placed in several places), then by id: the same answer whatever order the world was built in.
                var giver = _world.Population.Actors.Values.Where(quest.From).OrderBy(a => TownOf(a.At).Length == 0).ThenBy(a => a.Id).FirstOrDefault();
                client.Send(Script2002.Chat($"{quest.Title} (level {quest.Level}): {giver?.Name ?? "someone"}{(giver is null ? "" : $", {TownOf(giver.At)}")}.", 8));
            }
            if (offered.Count > 12) client.Send(Script2002.Chat($"…and {offered.Count - 12} more (@quests retail WORD narrows the list).", 8));
            return true;
        }
        // @quests abandon NAME: give up a quest you are on (its giver offers it again).
        if (command.StartsWith("@quests abandon", StringComparison.OrdinalIgnoreCase) && client.Playing is { } quitter && _world is not null)
        {
            var word = command.Length > 15 ? command[15..].Trim() : "";
            var matching = quitter.ActiveHunts.Keys.Select(id => _world.Population.HuntQuests.FirstOrDefault(q => q.Id == id))
                .OfType<HuntQuest>().Where(q => word.Length > 0 && q.Title.Contains(word, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matching.FirstOrDefault(q => q.Title.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } exact) matching = [exact];
            if (matching.Count != 1)
            {
                client.Send(Script2002.Chat(matching.Count == 0 ? "Name a quest you are on to give it up: @quests abandon NAME (@quests lists them)."
                                                                : $"Which one? {string.Join(", ", matching.Select(q => q.Title))}."));
                return true;
            }
            quitter.ActiveHunts.Remove(matching[0].Id);
            if (matching[0].Kind == QuestGoal.Delivery) RemoveCourierParcels(client, quitter, matching[0].Id);
            UpdateJournal(client, matching[0], 0x50000000);
            _characters.Save();
            client.Send(Script2002.Chat($"You give up {matching[0].Title}. Whoever gave it to you can give it again.", 8));
            return true;
        }
        if (!command.Equals("@quests", StringComparison.OrdinalIgnoreCase) || client.Playing is not { } character || _world is null) return false;
        if (character.ActiveHunts.Count == 0)
        {
            client.Send(Script2002.Chat("You are on no quest. People with work to give greet you as hunt givers; double-click one to take a quest.", 8));
            return true;
        }
        if (character.ActiveHunts.Count > 1)
            client.Send(Script2002.Chat($"You are on {character.ActiveHunts.Count} quests (of {MaxActiveQuests} at most):", 8));
        foreach (var (id, progress) in character.ActiveHunts)
        {
            if (_world.Population.HuntQuests.FirstOrDefault(q => q.Id == id) is not { } quest) continue;
            var giver = _world.Population.Actors.Values.FirstOrDefault(quest.From);
            var done = Progress(character, quest, progress);
            // One short line per quest (0.4.38, "unclutter the journal"): the full text is in the game's Quest window.
            client.Send(Script2002.Chat($"{quest.Title}: {ObjectiveOf(character, quest, done)}" + (done >= quest.Goal ? $". Return to {giver?.Name ?? "the one who sent you"}." : "."), 8));
        }
        return true;
    }

    /// <summary>
    /// Words in the game's own message window as well as chat (build 200, the 1.0.00 list's "native speech/choice windows"): the 2002
    /// client's DisplayMessage (0x82120024) opens its window with the text and an OK button, as seen in the real game on 4 December 2026.
    /// Not for a character who said @windows off.
    /// </summary>
    /// <summary>The 2002 game's own quest effects (portal.dat 0x1E000057, the effect table every player body names, as the level-up's):
    /// QuestBestow_Neutral when a quest is given, QuestAdvance_Neutral at each step, QuestComplete_Neutral at the hand-in (build 200, the 1.0.00
    /// list's "quest sounds"), played on the character for it and those round it, as the level-up is.</summary>
    private const uint QuestBestowEffect = 0x410004DE, QuestAdvanceEffect = 0x410004E0, QuestCompleteEffect = 0x410004E1;

    private void QuestEffect(Connection client, SavedCharacter character, uint effect)
    {
        if (client.SceneReady) BroadcastPlayer(client, DoFx(character.Id, character.Instance, ++client.BehaviorStamp, effect));
    }

    private static void Speak(Connection client, SavedCharacter character, string text)
    {
        if (!character.NoMessageWindows) client.Send(Script2002.MessageWindow(text));
    }

    private static uint HuntReward(HuntQuest quest, SavedCharacter character)
    {
        if (quest.XpBasisPoints == 0) return quest.XpCap;
        var current = PlayerProgression.ForNumber(character.Level);
        var next = PlayerProgression.ForNumber(character.Level + 1);
        var span = next.Experience - current.Experience;
        var reward = (ulong)((decimal)span * quest.XpBasisPoints / 10_000m);
        return (uint)Math.Min(quest.XpCap, Math.Min(reward, uint.MaxValue));
    }
}
