// SPDX-License-Identifier: AGPL-3.0-only
// The death/unlock sequence follows Pyrealium's recovered WM_Death handling (death notice 0x2B, interface lock 0x33).
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    private const uint LifestoneRecallSkill = 0x343;

    /// <summary>How many times each scripted request id has been seen, for the log file (see <see cref="HandleScript"/>).</summary>
    private readonly Dictionary<uint, int> _scriptRequests = new();

    /// <summary>
    /// Tells the game its player is dead: the notice it shows and the interface lock that offers Resurrect. Sent when the player
    /// dies and again when a character that was left dead enters the world.
    /// </summary>
    private void AnnounceDeath(Connection client, string reason)
    {
        client.Send(Script2002.DeathNotice(reason));
        client.Send(Script2002.LockPlayer(true));
    }

    /// <summary>
    /// Brings a dead player back with full health and vigor at its bound lifestone (or its starting place), and unlocks its
    /// interface. The game's Resurrect button sends this request; <c>@resurrect</c> in chat does the same.
    /// </summary>
    private void ResurrectPlayer(Connection client)
    {
        if (client.Playing is not { } character || character.Health != 0) return;
        character.Health = character.HealthCap; character.Vigor = character.VigorCap;
        PlayerRevived(client);
        client.Send(new RawMessage(0x1006B, OrderingType.PRIVATE_ORDERED,
            Script2002.Build(w => { w.Write(0x117u); w.Write(0u); })));
        Script2002.SendVitals(client, character);
        var destination = character.Binding is { } bound ? LifestoneArrival(bound) : Appearance.Find(character.Species, character.Sex)!.Start;
        Relocate(client, destination);
        client.Send(Script2002.LockPlayer(false));
        client.Send(Script2002.MovementFrozen(false));
        // Only now, alive and free to move, does the game hear of the death's inventory changes (DeathDropsGameplay).
        FlushDeathChanges(client, character);
        Log.Info($"{character.Name} was resurrected at cell 0x{destination.Cell:X8} ({(character.Binding is null ? "starting place" : "bound lifestone")}).");
    }

    /// <summary>Lifestone Recall: from the skills window or from <c>@recall</c>. Its vigor cost and recharge come from the installed skill.</summary>
    private bool RecallToLifestone(Connection client, SkillDefinition? skill)
    {
        if (client.Playing is not { } character) return false;
        if (character.Health == 0) { client.Send(Script2002.Chat("You cannot use skills while dead.")); return false; }
        var cooldown = SkillCooldownRemaining(character, LifestoneRecallSkill);
        if (cooldown > 0)
        { client.Send(Script2002.Chat($"This skill is still recharging. Try again in {Math.Ceiling(cooldown)} seconds.")); return false; }
        // The skill's vigor cost from the game data, a quarter on Kingsland's curve (KingslandScale).
        var cost = skill is null ? 0 : KingslandScale.Vigor(skill.Vigor);
        if (skill is not null && character.Vigor < cost) { client.Send(Script2002.Chat("You do not have enough vigor.")); return false; }
        if (character.Binding is not { } binding) { client.Send(Script2002.Chat("Bind to a lifestone before recalling.")); return false; }
        if (skill is not null) { character.Vigor -= cost; StartSkillCooldown(character, skill); }
        Relocate(client, LifestoneArrival(binding));
        Script2002.SendVitals(client, character);
        client.Send(Script2002.Chat("Lifestone Recall returned you to your bound lifestone.", 8));
        Log.Info($"{character.Name} recalled to cell 0x{binding.Cell:X8}.");
        return true;
    }

    private Placement LifestoneArrival(Placement destination)
    {
        if (!OutdoorGrid.IsOutdoor(destination.Cell)) return destination;
        // An outdoor binding saves where the character stood, which may have been while jumping or falling.
        var ground = _world?.Population.Surfaces.Ground(destination);
        return ground is not null && ground.Cell == destination.Cell && MathF.Abs(ground.Z - destination.Z) <= 2f
            ? ground : destination;
    }

    /// <summary>
    /// A quickslot change (<c>0x82120018</c> SetShortcut): a ShortcutInfo graph (native 0xAC: 0 for empty, 0x40000001 and a
    /// skill id, 0x40000002 and an item's two id words, 0x40000004 and a value), a zero field count and the slot as an integer.
    /// Layout from Pyrealium and the 2002 client's ShortcutInfo reader (ac2client.exe 0x59B450); the 2002 game has not yet been
    /// recorded sending one, so an unreadable request is logged in full rather than guessed at.
    /// </summary>
    private void SetShortcut(Connection client, byte[] arguments)
    {
        if (client.Playing is not { } character) return;
        if (!TryReadShortcut(arguments, out var slot, out var kind, out var value))
        {
            Log.Info($"{character.Name}: a quickslot request could not be read ({arguments.Length} bytes): {Convert.ToHexString(arguments.AsSpan(0, Math.Min(arguments.Length, 128)))}");
            return;
        }
        if (slot >= Script2002.HotbarSlots) { Log.Info($"{character.Name}: quickslot {slot} is out of range."); return; }
        if (kind == SavedShortcut.Item && character.Items.All(item => item.Id != value))
        { client.Send(Script2002.Chat("That item is not in your inventory.")); return; }
        if (kind == SavedShortcut.Skill && !character.Skills.ContainsKey((uint)value))
        { client.Send(Script2002.Chat("Train that skill before putting it on the quickslot bar.")); return; }

        // The bar the player was looking at (the species' basic attacks) becomes theirs, so changing one slot keeps the others.
        OwnBar(character);
        if (kind == 0) character.Hotbar.Remove(slot);
        else character.Hotbar[slot] = new SavedShortcut { Kind = kind, Value = value };
        _characters.Save();
        Log.Info($"{character.Name}: quickslot {slot} " + (kind == 0 ? "cleared." : $"set to 0x{kind:X8} 0x{value:X}."));
    }

    internal static bool TryReadShortcut(byte[] arguments, out uint slot, out uint kind, out ulong value)
    {
        slot = 0; kind = 0; value = 0;
        if (arguments.Length is < 36 or > 256 || arguments.Length % 4 != 0) return false;
        uint W(int i) => BitConverter.ToUInt32(arguments, i * 4);
        var count = arguments.Length / 4;
        if (W(0) != 5 || W(1) != 1 || W(2) == 0 || W(3) != 0x44000100 || W(4) != 0 || W(5) != 0xFFFF00AC) return false;
        var at = 7;
        switch (W(6))
        {
            case 0: break;
            case SavedShortcut.Skill or SavedShortcut.Enumeration: kind = W(6); value = W(7); at = 8; break;
            case SavedShortcut.Item: kind = W(6); value = W(7) | ((ulong)W(8) << 32); at = 9; break;
            default: return false; // text and later kinds are not stored
        }
        if (at + 3 != count || W(at) != 0 || W(at + 1) != 1) return false;
        slot = W(at + 2);
        return true;
    }

    /// <summary>
    /// Chat commands any player may use, so the basics stay reachable when a game window does not respond:
    /// <c>@resurrect</c>, <c>@recall</c> and <c>@help</c>.
    /// </summary>
    private bool HandlePlayerCommand(Connection client, string text)
    {
        if (client.Playing is not { } character) return false;
        var command = text.Trim();
        if (!command.StartsWith('@')) return false;
        switch (command.ToLowerInvariant())
        {
            case "@resurrect":
                if (character.Health != 0) client.Send(Script2002.Chat("You are not dead."));
                else ResurrectPlayer(client);
                return true;
            case "@recall":
                if (!character.Skills.ContainsKey(LifestoneRecallSkill)) { client.Send(Script2002.Chat("Lifestone Recall is not trained.")); return true; }
                SkillDefinition? skill = null;
                _world?.Population.Skills.TryGetValue(LifestoneRecallSkill, out skill);
                RecallToLifestone(client, skill);
                return true;
            case "@arwic":
                TravelToArwic(client);
                return true;
            case "@torch":
                // A torch in a free hand, for the dark of the dungeons (TorchGameplay.cs).
                LendTorch(client, character, null);
                return true;
            case "@news":
                // Kingsland's storyline chapter, what is under way, and when the next raid and roaming boss are due.
                TellStory(client, withTimes: true);
                return true;
            case "@help":
                client.Send(Script2002.Chat("Commands: @resurrect (when dead), @recall (Lifestone Recall to your bound lifestone), @torch (a torch in your hand, for the dark of the dungeons), " +
                                            "@news (the storyline chapter and the next raid and roaming boss), @incursions (regional waves and leaders), " +
                                            "@npcs [name] (find nearby NPCs or search by name), " +
                                            "@dungeons [name] (dungeons for your level and where their portals are), " +
                                            "@shop and @buy N (after double-clicking a vendor), " +
                                            "@equipstyle E, D, A, B or C (how the server answers an equip), " +
                                            "@chat (world chat channels), @talk [NAME], @topics, @ask SUBJECT (NPC information), " +
                                            "@invite NAME, @accept, @decline, @f [MESSAGE], @lead NAME, @dismiss NAME (fellowships), " +
                                            "@items, @give NAME N, @take, @pay NAME N (trading), @swear NAME, @patron NAME, @break, @allegiance, @a MESSAGE, " +
                                            "@kingdom, @pledge, @renounce, @k MESSAGE, @trainable [WORD], @duel [NAME], " +
                                            "@glyphs [NAME] (vault glyphs: what you carry, which vault each opens, who drops them), " +
                                            "@update (what Kingsland's latest content update brought), @events (community events on now and coming), " +
                                            "@objectives (the goals all Kingsland works on together), " +
                                            "@quests (the quests you are on and how far along), @quests abandon NAME, @quests retail [WORD] " +
                                            "(the game's own quests and who gives them), @couriers (the delivery route), @effects, @emotes, @emote NAME, @music 1-10, @music stop, " +
                                            "@crafting, @recipes WORD, @recipe ID, @craft ID; @materials, @material NAME COUNT (at a vendor), @survey [NAME], " +
                                            "@pvp (where players may fight each other), @territories (which kingdom holds what), " +
                                            "@movecheck (your speed; moves faster than anyone can run are put back), " +
                                            "@compass on or off (the Compass in the top right at each login; /radar coordinates on shows your map coordinates on it), " +
                                            "@quickslots (your attack techniques on the quickslot bar), " +
                                            (CharacterAttributes.Enabled ? "@attributes (your eight attributes and what each does; 5 points come with every level), " : "") +
                                            "@friends, @family [add|remove NAME], @telepathy NAME MESSAGE, @meet NAME, @meet accept or decline (friends and family who have each other), " +
                                            "@trophies (the creature trophies you carry and the recipes that use them), " +
                                            "@bounty (heads to a hunt giver for experience), @sell parts (heads, parts and trophies at an open shop), @cook (roast cut parts), @help. " +
                                            "Admin accounts: @host COMMAND (the host's commands; @host lists them), " +
                                            "@gm, @gm on, @gm off (GM mode: high health, defence and gold), @maxlevel (GM mode only: the maximum level). " +
                                            "With --dev: @hunt, @start, @xp N, @gold N, @hurt N, @calm, @weaken PERCENT, @item ID, @fill [N] [ID], @examine NAME, @goto NAME, @raid [N], @boss, @event end, @objective add N, " +
                                            "@glyph NAME, @glyphs always.", 8));
                return true;
            // The game's own Compass, its radar in the top right (UiLayout.CompassWindow): on at every login unless turned off here.
            case "@compass" or "@compass on" or "@compass off":
                if (command.Length > 8) { character.CompassOff = command.EndsWith("off", StringComparison.OrdinalIgnoreCase); _characters.Save(); }
                // The options profile goes out again with the window layout, the Compass in it as chosen.
                client.Send(Script2002.Initialize(character));
                client.Send(Script2002.Chat(character.CompassOff
                    ? "The Compass is off: it stays closed when you enter the world (@compass on brings it back). The game's Radar key still shows it meanwhile."
                    : "The Compass is on: it shows in the top right each time you enter the world (@compass off hides it). The game's Radar key shows " +
                      "or hides it meanwhile; /radar coordinates on adds your map coordinates to it.", 8));
                return true;
            case "@movecheck":
                client.MovementReports = !client.MovementReports;
                client.Send(Script2002.Chat($"Movement check reports {(client.MovementReports ? "on" : "off")}. " +
                                            $"Fastest normal move so far {client.Movement.Fastest:0.0} m/s; " +
                                            $"{client.Movement.Reported} move(s) faster than {MovementTracker.MaxSpeed:0} m/s. " +
                                            (RefuseFastMoves ? "Such moves are refused: you are put back." : "This server only logs such moves."), 8));
                return true;
            case "@equipstyle":
                client.Send(Script2002.Chat($"Equip style {client.EquipStyle}. Type @equipstyle E (the default), D, A, B or C to change it.", 8));
                return true;
            case "@equipstyle a" or "@equipstyle b" or "@equipstyle c" or "@equipstyle d" or "@equipstyle e":
                client.EquipStyle = char.ToUpperInvariant(command[^1]);
                client.Send(Script2002.Chat($"Equip style {client.EquipStyle}: " + client.EquipStyle switch
                {
                    'A' => "re-create the items, the weapon leaving the hand first.",
                    'B' => "re-create the items, the weapon entering the hand first.",
                    'C' => "answer only, nothing re-created, the weapon entering the hand first.",
                    'D' => "the game moves the items itself, nothing re-created, the weapon leaving the hand first, its model not moved (before 0.4.51).",
                    _ => "the game moves the items itself, nothing re-created, the weapon leaving the hand first, its model put in the hand (the default)."
                } + " Before trying another style, go back to the character list and enter again, so the pack starts clean " +
                    "(the style stays until you quit the game).", 8));
                Log.Info($"{character.Name} chose equip style {client.EquipStyle}.");
                return true;
            default:
                return false;
        }
    }
}
