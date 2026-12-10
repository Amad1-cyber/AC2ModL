namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private static readonly Dictionary<string, string> WorldLessons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chat"] = "Press Enter to speak nearby. For world chat use @general MESSAGE, @trade MESSAGE or @lfg MESSAGE. " +
            "@chat lists rooms and membership. Private tells use the game's Tell command. The retired GUN service's room panel is not connected.",
        ["quests"] = "Use @npcs NAME to find people. Double-click a hunt giver to hear available work, your progress or claim a completed hunt. " +
            "Follow the hunt's named creatures and return to its giver. @couriers lists the four-stage delivery route; its parcels go to the named recipients. Some Kingsland hunts name a substitute creature explicitly.",
        ["shops"] = "Use @npcs Vendor to locate a trader. Stand nearby and double-click them, then use @shop and @buy NUMBER. " +
            "Check the price, species and equipment slot before buying. Creatures award gold.",
        ["skills"] = "Open Skills to train, raise or untrain. Training costs skill credits; raising costs experience and respects prerequisites. " +
            "Drag trained active skills onto the quickslot bar to use them. The Skills panel itself does not cast. Some spell and special-attack effects are still unfinished.",
        ["professions"] = "Humans, Lugians and Tumeroks each have six professions in their skill trees. Adept skills become available from level 15. " +
            "Inspect each skill's prerequisites and exclusions before spending credits. Full profession restrictions and combat effects are still being restored.",
        ["travel"] = "Double-click a nearby lifestone to bind. Drag Lifestone Recall from Skills to a quickslot to return, or use @recall. " +
            "@dungeons lists dungeon levels and where their portals stand (the portal hall beside the Lugian halls); each dungeon has an exit back. Portals may require a level.",
        ["combat"] = "Select a living enemy and use a trained attack on your quickslot bar. Weapons and skills must suit each other; watch health and vigor. " +
            "Creatures may notice and chase you. Double-click a defeated creature to open its loot. Armour protects you and skills apply recovered damage and healing effects. Buffs, summons and retail combat values remain unfinished.",
        ["inventory"] = "Double-click or drag equipment to wear it. Clothing must fit your species and slot. Examine items for their names and requirements. " +
            "Double-click a corpse to loot it. Moving items within the pack and dropping them are still unfinished.",
        ["death"] = "Use Resurrect after death. You return to your bound lifestone, or your starting place. " +
            "Creature deaths cost 5 vitae points, up to 40; earning experience restores vitae. PvP deaths cost no vitae. Arriving grants protection from creatures for 10 seconds.",
        ["fellowships"] = "The Fellowship panel can create, leave and disband a fellowship. Use @invite NAME, @accept or @decline, and @f MESSAGE. " +
            "Nearby living fellows share experience; @lead NAME passes leadership and @dismiss NAME removes a member. @lfg MESSAGE finds companions.",
        ["allegiance"] = "Use @swear NAME to ask for a patron; they answer @patron NAME. Vassals pass 10% of earned experience upward. " +
            "@allegiance describes your links, @a MESSAGE speaks to the allegiance, and @break leaves your patron.",
        ["kingdoms"] = "The Order of Dereth, Shadow and Dominion are the three kingdoms. Their stones describe their beliefs. " +
            "Use @kingdom to find a stone and @pledge there to join. @k MESSAGE speaks to your kingdom. @pvp and @territories explain conflict zones; @glyphs explains vault keys. Original vault progression is unfinished.",
        ["crafting"] = "Use the 2002 Craft tab for recipes installed in the retail client. Kingsland's optional forge bench exposes additional authored armoury recipes. " +
            "The @craft and @materials commands and the separate @vocations experience are Kingsland additions, not retail Craft 2.0. " +
            "Retail server-side crafting formulas are unavailable in the client data and have not been reconstructed.",
        ["world"] = "Kingsland spans Osteth, Omishan and Linvak. Use @news for the current storyline. " +
            "Raids and roaming bosses are announced as world events. @incursions lists regional waves and their leaders. @npcs finds people; @dungeons finds dungeon portals appropriate to your level."
    };

    private bool HandleConversationCommand(Connection client, string text)
    {
        var parts = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts[0].ToLowerInvariant() is not ("@talk" or "@topics" or "@ask" or "@reply")) return false;
        if (_world is null || client.Playing is not { } character) return true;
        var action = parts[0].ToLowerInvariant();
        var argument = parts.Length > 1 ? parts[1] : "";
        WorldActor? npc;
        if (action == "@talk" && argument.Length > 0)
        {
            var nearby = _world.Population.Near(Position(character), 8).Where(a => a.IsNpc && client.Visible.Contains(a.Id)).ToArray();
            var matches = nearby.Where(a => NpcPopulation.Plain(a.Name).Equals(argument, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) matches = nearby.Where(a => a.Name.Contains(argument, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Select(a => WorldPopulation.NpcIdentity(a)).Distinct().Count() > 1)
            { client.Send(Script2002.Chat("More than one nearby NPC matches. Select one or use its full name.", 8)); return true; }
            npc = matches.MinBy(a => WorldPopulation.Distance(Position(character), a.At));
        }
        else npc = _world.Population.Actors.GetValueOrDefault(action == "@reply" ? client.ConversationNpc : client.Target);
        if (npc is not { IsNpc: true } || !client.Visible.Contains(npc.Id) || WorldPopulation.Distance(Position(character), npc.At) > 8)
        { client.Send(Script2002.Chat("Select an NPC within 8 metres, or use @talk NAME nearby. @npcs helps you find one.", 8)); return true; }
        if (character.Health == 0)
        { client.Send(Script2002.Chat("Use Resurrect before talking to people.", 8)); return true; }
        Select(client, npc.Id);
        client.ConversationNpc = npc.Id;
        if (action == "@reply")
        {
            switch (argument)
            {
                case "1": argument = "about"; break;
                case "2": UseHuntNpc(client, npc); TellJournal(client); return true;
                case "3": if (!OpenNpcShop(client, npc)) client.Send(Script2002.Chat($"{npc.Name}: I have no shop.", 8)); return true;
                case "4": argument = "story"; break;
                case "5": TellTrainable(client, character); TellSkills(client, character, ""); return true;
                case "6": client.ConversationNpc = 0; client.Send(Script2002.Chat($"{npc.Name}: Farewell, {character.Name}.", 8)); return true;
                default: TellConversationChoices(client, npc); return true;
            }
        }
        if (action == "@talk")
        {
            UseWorldObject(client, npc.Id);
            return true;
        }
        if (action == "@topics" || argument.Length == 0)
        {
            client.Send(Script2002.Chat($"{npc.Name}: @ask about; @ask story; " + string.Join(", ", WorldLessons.Keys) + ".", 8));
            if (npc.Topics.Count > 0) client.Send(Script2002.Chat($"@ask 1 through @ask {npc.Topics.Count} reads every recovered conversation page.", 8));
            return true;
        }
        var subject = argument.ToLowerInvariant();
        string answer;
        if (subject == "about")
            answer = npc.Description.Length > 0 ? npc.Description : $"I am {npc.Name}, a resident of Kingsland.";
        else if (subject == "story")
        {
            if (npc.Topics.Count == 0) answer = "No further story has been recovered for me. Ask about the world or any subject in @topics.";
            else
            {
                var page = client.NpcTopicIndex.GetValueOrDefault(npc.Id) % npc.Topics.Count;
                client.NpcTopicIndex[npc.Id] = (page + 1) % npc.Topics.Count;
                answer = $"Page {page + 1}/{npc.Topics.Count}: {npc.Topics[page]}";
            }
        }
        else if (int.TryParse(subject, out var number) && number > 0 && number <= npc.Topics.Count)
            answer = $"Page {number}/{npc.Topics.Count}: {npc.Topics[number - 1]}";
        else if (!WorldLessons.TryGetValue(subject, out answer!))
            answer = "I do not know that subject. Use @topics for the list.";
        // Standard text also reaches a player who has disabled ambient Say in their chat filter.
        client.Send(Script2002.Chat($"{npc.Name}: {answer}", 8));
        return true;
    }

    private void TellConversationChoices(Connection client, WorldActor npc) => client.Send(Script2002.Chat(
        $"{npc.Name} — @reply 1: About; 2: Quests; 3: Shop; 4: Story; 5: Skills; 6: Goodbye. @topics lists more questions.", 8));
}
