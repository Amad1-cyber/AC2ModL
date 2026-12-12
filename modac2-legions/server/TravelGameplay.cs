using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed partial class GameServer
{
    /// <summary>
    /// At start-up: a character bound within 8 m of where a moved lifestone stood (AddedLifestones.Moves) is bound beside it where
    /// it stands now, 2 m in front of it, as binding there would have put it (a binding keeps the spot one stood on).
    /// </summary>
    private void RebindMovedLifestones()
    {
        var moved = 0;
        foreach (var (block, x, y, now) in AddedLifestones.Moves)
            foreach (var character in _characters.All.Where(c => c.Binding is { } b && b.Cell >> 16 == block &&
                                                                (b.X - x) * (b.X - x) + (b.Y - y) * (b.Y - y) < 64))
            {
                var half = now.Heading * MathF.PI / 128; // the lifestone's front, 2 m out
                character.Binding = now with { X = now.X - 2 * MathF.Sin(half), Y = now.Y - 2 * MathF.Cos(half) };
                moved++;
            }
        // A lifestone taken out (content/lifestones.json "removed"): the characters bound where it stood are bound beside the nearest lifestone left.
        var lifestones = _world?.Population.Actors.Values.Where(a => a.IsLifestone).ToList() ?? [];
        var rebound = 0;
        if (lifestones.Count > 0)
            foreach (var (block, x, y) in AddedLifestones.Removed)
                foreach (var character in _characters.All.Where(c => c.Binding is { } b && b.Cell >> 16 == block && (b.X - x) * (b.X - x) + (b.Y - y) * (b.Y - y) < 64))
                {
                    var from = character.Binding!;
                    var stone = lifestones.Select(l => (Stone: l, Far: WorldPopulation.Distance(from, l.At))).Where(p => float.IsFinite(p.Far)).OrderBy(p => p.Far).Select(p => p.Stone).FirstOrDefault();
                    if (stone is null) continue;
                    var half = stone.At.Heading * MathF.PI / 128;
                    character.Binding = stone.At with { X = stone.At.X - 2 * MathF.Sin(half), Y = stone.At.Y - 2 * MathF.Cos(half) };
                    rebound++;
                }
        if (moved == 0 && rebound == 0) return;
        _characters.Save();
        if (moved > 0) Log.Info($"Lifestones: {moved} character(s) bound where a moved lifestone stood are bound beside it where it stands now.");
        if (rebound > 0) Log.Info($"Lifestones: {rebound} character(s) bound where a lifestone was taken out are bound beside the nearest one left.");
    }

    /// <summary>How long (s) after a relocation the old scene's objects stay before they are taken away.</summary>
    internal const float OldSceneSeconds = 5;

    private void Relocate(Connection client, Placement destination)
    {
        var character = client.Playing!;
        StopMusic(client);
        StopGathering(client, notify: true);
        // End the old interaction before tearing down its scene. In particular a recall
        // must not leave a corpse window or a merchant pointing into the previous landblock. Only the window that is open: closing
        // every corpse that holds the player's loot also named corpses the game had already taken from its scene, and the game
        // crashed on that (Connection.Send; 30 November 12:54, the player's own death corpse after Resurrect and an @tp).
        CloseShopWindow(client, tell: false); // its items go while the vendor is still in view (ShopWindowGameplay.cs)
        CloseCraftBench(client, tell: false); // and the crafting bench's while its forge is (CraftBenchWindow.cs)
        if (client.OpenLoot != 0) client.Send(Script2002.ClosedLoot(client.OpenLoot));
        client.ShopActor = 0; client.ShopExpiresAt = 0;
        client.ProtectedUntil = Elapsed + CreatureAggression.ArrivalGrace;
        // Existing pursuers must also release this character. The perception check
        // respects arrival protection, but an already assigned target bypasses it.
        if (_world is not null)
            foreach (var pursuer in _world.Population.Actors.Values.Where(a => a.IsCreature && a.Attacker == character.Id))
            {
                pursuer.Attacker = 0;
                pursuer.NextAggroCheck = client.ProtectedUntil;
            }
        if (destination.Cell >> 16 != Position(character).Cell >> 16) client.TeleportStamp++;
        else client.ForceStamp++;
        client.PositionStamp++;
        character.Position = destination;
        client.Movement.Reset(destination.Cell, destination.X, destination.Y, Elapsed); // a move the server made is not the player's speed
        BroadcastPlayerPosition(client, destination, ((uint)destination.Heading << 24) | 0x007F7F7Fu);
        ScheduleWarmups(client); // placed in view of the players who still see them: told again a few times (a first jump after a placement is otherwise not drawn)
        _characters.Save();
        SetCombat(client, false); ChangeTarget(client, 0);
        client.Send(ForcedMove(client, destination));
        if (character.Health > 0)
        {
            // Some relocations stay in the current scene. Release movement now and after the client takes the new stamp.
            client.ReleaseAfterMove = true;
            client.Send(Script2002.MovementFrozen(false));
        }
        // The old scene's objects stay a few seconds more while the new one is made: an attack's story (its swing, missile and
        // hit hooks) still running in the game names its target, and the game's script engine crashed when that target was
        // destroyed under it (ac2client.exe+0x3F72D: 29 November 18:24 after Resurrect, 30 November 01:36 after a portal taken
        // in the middle of a fight).
        client.KeepSceneUntil = Elapsed + OldSceneSeconds;
        client.SceneCompletionPending = true;
        RefreshScene(client);
        client.WorldUseReadyAt = Elapsed + 5;
        Log.Info($"{character.Name} travelled to cell 0x{destination.Cell:X8}.");
    }

    /// <summary>A move the server makes the player's game take: it carries stamps newer than the game's own.</summary>
    private static RawMessage ForcedMove(Connection client, Placement destination)
    {
        var character = client.Playing!;
        return new RawMessage(0x10086, OrderingType.UNORDERED, Script2002.Build(data =>
        {
            data.Write(character.Id); data.Write(character.Instance); data.Write((ushort)0);
            data.Write(client.ClientTime); data.Write(destination.Cell);
            data.Write(destination.X); data.Write(destination.Y); data.Write(destination.Z);
            data.Write(((uint)destination.Heading << 24) | 0x007F7F7Fu); data.Write(4u);
            data.Write(client.PositionStamp); data.Write(client.ForceStamp); data.Write(client.TeleportStamp); data.Write((ushort)0);
        }));
    }

    /// <summary>
    /// A move the movement check refused: the player goes back to the last position it accepted. Unlike a journey
    /// (<see cref="Relocate"/>) nothing else changes: no fight is ended and the check keeps its overdrawn allowance, so trying
    /// again at once is refused again. The game is in <paramref name="reportedCell"/>'s landblock; a different one needs a teleport.
    /// </summary>
    private void PutBack(Connection client, Placement to, uint reportedCell)
    {
        if (to.Cell >> 16 != reportedCell >> 16) client.TeleportStamp++;
        else client.ForceStamp++;
        client.PositionStamp++;
        client.Playing!.Position = to;
        BroadcastPlayerPosition(client, to, ((uint)to.Heading << 24) | 0x007F7F7Fu);
        client.Send(ForcedMove(client, to));
        _positionsChanged = true;
    }

    private static RawMessage Used(SavedCharacter character, WorldActor actor, Placement destination)
    {
        var f = Enumerable.Repeat(Script2002.Int(0), 20).ToArray();
        f[0] = Script2002.Ref(2); f[1] = Script2002.Ref(uint.MaxValue);
        f[2] = ((uint)actor.Id, 0x84); f[3] = ((uint)(actor.Id >> 32), 0xCD);
        f[4] = Script2002.Ref(3); f[5] = (0x1F, 4);
        f[6] = ((uint)character.Id, 0x84); f[7] = ((uint)(character.Id >> 32), 0xCD);
        f[8] = (0xBF800000, 3); f[9] = (0, 0x82); f[10] = (0, 0xCD);
        f[11] = Script2002.Int(0); f[12] = (0, 0x82); f[13] = (0, 0xCD);
        f[15] = Script2002.Ref(uint.MaxValue); f[17] = Script2002.Int(0x13C);
        if (actor.IsPortal) {
            f[8] = (0, 4); f[11] = Script2002.Int(0);
            f[12] = ((uint)character.Id, 0x84); f[13] = ((uint)(character.Id >> 32), 0xCD);
            f[17] = Script2002.Int(0x3B4); f[18] = Script2002.Int(1);
        }
        var half = destination.Heading * MathF.PI / 255;
        return Script2002.Call(0x82160021, Script2002.Build(data => Script2002.Graph(data,
            Script2002.Object(0x245, f), Script2002.Native(0x6A, 0x4E1AEC40, 0x25000014, 0),
            Script2002.Native(0x5A, destination.Cell, BitConverter.SingleToUInt32Bits(destination.X),
                BitConverter.SingleToUInt32Bits(destination.Y), BitConverter.SingleToUInt32Bits(destination.Z),
                BitConverter.SingleToUInt32Bits(MathF.Cos(half)), 0, 0, BitConverter.SingleToUInt32Bits(-MathF.Sin(half))))));
    }

    /// <summary>
    /// The 2002 game's portal effect (Portal_Use 0x410004FA in the player bodies' effect table 0x1E000057: a swirl and its sound; build
    /// 221's sound pass), on a traveller leaving through a portal, for those who see them go. Not for the traveller: their own game
    /// answers the portal's use itself, and the effect would be cut short by their journey.
    /// </summary>
    internal const uint PortalUseEffect = 0x410004FA;

    private void PortalSwirl(Connection traveller, SavedCharacter character)
    {
        var effect = DoFx(character.Id, character.Instance, ++traveller.BehaviorStamp, PortalUseEffect);
        foreach (var viewer in _clients.Values.Where(c => c != traveller && c.SceneReady && c.Visible.Contains(character.Id))) viewer.Send(effect);
    }

    private void UseWorldObject(Connection client, ulong id)
    {
        var character = client.Playing!;
        if (PickupGroundItem(client, id) || PickupCraftItem(client, id)) return;
        // One's own corpse is only shown after Resurrect (DeathDropsGameplay): a dead owner reaching for it is told why.
        if (character.Health == 0 && _deathCorpses.TryGetValue(id, out var owner) && owner.Id == character.Id)
        { client.Send(Script2002.Chat("You must be alive to recover your corpse. Use Resurrect, then return to it.")); return; }
        if (_world is null || !_world.Population.Actors.TryGetValue(id, out var actor) || !client.Visible.Contains(id))
        { client.Send(Script2002.Chat("That world object is not available.")); return; }
        if (actor.CraftSign)
        {
            if (character.Health == 0) client.Send(Script2002.Chat("You must be alive to read the sign."));
            else if (WorldPopulation.Distance(Position(character), actor.At) > 4) client.Send(Script2002.Chat("Move closer to read the sign."));
            else if (client.WorldUseReadyAt <= Elapsed)
            {
                client.Send(Script2002.Chat($"{actor.Name}: {actor.Description}", 8));
                Speak(client, character, $"{actor.Name}\n\n{actor.Description}"); // a sign read in the game's own window too (build 200)
                client.LastWorldUse = id;
                client.WorldUseReadyAt = Elapsed + 1;
            }
            return;
        }
        if (_deathCorpses.ContainsKey(id)) { OpenCorpse(client, actor); return; }
        if (OpenChest(client, actor)) return; // a treasure chest (TreasureChestGameplay.cs)
        // A communal forge first: it has a mine's entity (CraftingVocations.ForgeEntity), so the mining code would take it for a stone.
        if (UseForge(client, actor)) return; // a communal forge (CraftingVocations.cs)
        if (UseProp(client, actor)) return; // a Standing Torch (DungeonProps.cs): it has a mine's entity too
        if (UseExcavationObject(client, actor)) return; // the Cragstone Blueprints in the Old Cragstone Library (CragstoneExcavation.cs)
        if (character.Health > 0 && UseMine(client, actor)) return; // a mining stone (MiningGameplay.cs)
        if (character.Health == 0) { client.Send(Script2002.Chat("You cannot use world objects while dead.")); return; }
        if (WorldPopulation.Distance(Position(character), actor.At) > (actor.IsNpc ? 8 : IsShard(actor) ? ShardReach : 4))
        { client.Send(Script2002.Chat(actor.IsNpc
            ? $"Move closer (within 8 metres) to talk to {actor.Name}; you are {WorldPopulation.Distance(Position(character), actor.At):0} metres away."
            : "Move closer to use that object.", 8)); return; }
        if (client.WorldUseReadyAt > Elapsed)
        {
            // The game sends one use per double-click; a second one on the corpse whose window was just sent gets that
            // window again (the corpse's items are already in the game's view), not a refusal.
            if (client.LastWorldUse == id && actor.IsCreature && actor.Health == 0)
            {
                client.Send(Script2002.OpenedLoot(id, _corpseLoot.TryGetValue(id, out var open) && open.Owner == character.Id
                    ? open.Items.Select(item => item.Id) : []));
                return;
            }
            client.Send(Script2002.Chat("Wait a moment before using another world object.")); return;
        }
        client.LastWorldUse = id;
        if (UseVaultShard(client, character, actor)) return; // a vault's story shard (VaultShardGameplay.cs)
        if (actor.IsCreature && actor.Health == 0)
        {
            OpenCorpse(client, actor);
            client.WorldUseReadyAt = Elapsed + 1;
        }
        else if (actor.IsPortal)
        {
            if (actor.Destination is not { } destination) { client.Send(Script2002.Chat("This portal's destination has not been recovered for the 2002 world.")); return; }
            // A dungeon's exit leads to the portal hall nearest the traveller's own place (bound lifestone, else starting place).
            if (actor.HallExits is { Count: > 0 } halls)
            {
                var home = character.Binding ?? Appearance.Find(character.Species, character.Sex)!.Start;
                var nearest = halls.MinBy(h => WorldPopulation.Distance(home, h.At) is var d && float.IsFinite(d) ? d : float.MaxValue);
                destination = halls.All(h => !float.IsFinite(WorldPopulation.Distance(home, h.At)))
                    ? halls.FirstOrDefault(h => h.Hall == (character.Species == SpeciesType.Lugian ? "the Lugian halls" : "Arwic"), halls[0]).At
                    : nearest.At;
            }
            // A dungeon the 2002 game never finishes drawing (1.0.1: the New Arwic Mines, a portal tunnel without end while its creatures struck
            // the traveller unseen): the portal says where to go instead.
            if (actor.Sealed is { } sealedPortal) { client.Send(Script2002.Chat(sealedPortal)); return; }
            if (character.Level < PlayerProgression.Reachable(actor.RequiredLevel)) { client.Send(Script2002.Chat($"This portal requires level {PlayerProgression.Reachable(actor.RequiredLevel)}.")); return; }
            if (!OpenVault(client, character, actor)) return; // a vault's portal opens for its glyph (GlyphGameplay.cs)
            if (!PassLibraryPortal(client, character, actor)) return; // the Old Cragstone Library opens for its seal (CragstoneExcavation.cs)
            Log.Info($"{character.Name} used portal 0x{actor.Id:X16} to cell 0x{destination.Cell:X8} " +
                     $"(selection 0x{client.ClientSelection:X16}, examined 0x{client.Examined:X16}).");
            PortalSwirl(client, character);
            client.Send(Used(character, actor, destination)); Relocate(client, destination);
        }
        else if (actor.IsLifestone)
        {
            character.Binding = Position(character); _characters.Save();
            SetCombat(client, false);
            BroadcastPlayer(client, Behavior(character.Id, character.Instance, ++client.BehaviorStamp, 0x41000022));
            client.Send(Used(character, actor, character.Binding));
            // The 2002 game uses skills only from the quickslot bar (its skills window can train, raise and untrain, nothing
            // else): CPlayer fn 0x115 -> CCombatSystem fn 0x7 -> the use request 0x8204000B, which recalls (skill 0x343).
            client.Send(Script2002.Chat("You are now bound to this lifestone. To return here, drag Lifestone Recall from your skills " +
                                        "window onto the quickslot bar and use it there (or type @recall).", 8));
            Log.Info($"{character.Name} bound to lifestone 0x{actor.Id:X16} at cell 0x{character.Binding.Cell:X8}.");
            client.WorldUseReadyAt = Elapsed + 2;
        }
        else if (actor.IsNpc)
        {
            Select(client, actor.Id);
            client.ConversationNpc = actor.Id;
            // Heads handed in first to a townsperson who gives hunts (BodyPartsGameplay.cs, 0.4.73); the click goes on to their quests.
            if (!actor.CraftPerson && _huntGivers.Contains(WorldPopulation.NpcIdentity(actor))) TurnInHeads(client, character, actor);
            // A kingdom's stone, shrine or fort grants its skills to its members (KingdomGameplay.cs), after any errand to it.
            var questHandled = UseHuntNpc(client, actor) || (!actor.CraftPerson && UseKingdomShrine(client, character, actor));
            var shopOpened = (!questHandled || actor.CraftMerchant) && OpenNpcShop(client, actor);
            if (!questHandled && !shopOpened && actor.Topics.Count > 0)
            {
                var index = client.NpcTopicIndex.GetValueOrDefault(actor.Id) % actor.Topics.Count;
                client.Send(Script2002.Chat(actor.Topics[index], 8));
                client.NpcTopicIndex[actor.Id] = (index + 1) % actor.Topics.Count;
            }
            // A resident with no task, stock or story of its own talks (content/npc-life.json).
            else if (!questHandled && !shopOpened && actor.RebuiltNpc && actor.NpcRole != "point" && SpeakAsResident(client, actor)) { }
            // A teaching stone teaches and a kingdom stone tells its kingdom's purpose: the object's own text from the data.
            else if (!questHandled && !shopOpened && actor.Description.Length > 0)
            {
                client.Send(Script2002.Chat($"{actor.Name}: {actor.Description}", 8));
                // A teaching stone also says what the character can train now (as @trainable does).
                if (actor.Name.Contains("Teaching", StringComparison.OrdinalIgnoreCase) || actor.Name.Contains("Trainer", StringComparison.OrdinalIgnoreCase))
                    TellTrainable(client, character);
            }
            else if (!questHandled && !shopOpened)
                client.Send(Script2002.Chat($"{actor.Name}: Welcome to Kingsland. Use @topics to ask about adventuring, travel, skills and the world.", 8));
            TellConversationChoices(client, actor);
            client.WorldUseReadyAt = Elapsed + 0.25f;
        }
    }

    private void ReadWorldUse(Connection client, AC2Reader data)
    {
        if (data.ReadUInt32() != 5) throw new InvalidDataException("Expected use-object graph.");
        var count = data.ReadUInt32();
        if (count is 0 or > 8) throw new InvalidDataException("Invalid use-object graph size.");
        for (var i = 0; i < count; i++) data.ReadUInt32();
        if (data.ReadUInt32() != 0x44000100 || data.ReadUInt32() != 0 || data.ReadUInt32() != 0x02450000 || data.ReadUInt32() != 20)
            throw new InvalidDataException("Unknown 2002 use-object layout.");
        var fields = Enumerable.Range(0, 20).Select(_ => data.ReadUInt32()).ToArray();
        var character = client.Playing!;
        var owner = fields[6] | ((ulong)fields[7] << 32);
        if (owner != character.Id) throw new InvalidDataException("Use-object owner mismatch.");
        var item = fields[2] | ((ulong)fields[3] << 32);
        var target = fields[9] | ((ulong)fields[10] << 32);
        if (character.Items.Any(saved => saved.Id == item))
        {
            // The real client can send repeated uses of the same item within a few milliseconds, toggling it back off. After a stall it
            // sends a queue of them in bursts a second or more apart (5 December 07:11: 57 uses of the Copper Squire Sword in three bursts
            // over 1.4 seconds, the second burst unequipping what the first equipped: your "the weaponry sometimes blinks and is not shown").
            // From the third in a burst, the item's uses are one use until two quiet seconds have passed (build 219).
            var repeated = client.LastInventoryUse == item && (Elapsed - client.InventoryUseAt < 0.1f || Elapsed < client.InventoryFloodUntil);
            if (!repeated)
            {
                client.LastInventoryUse = item;
                client.InventoryUseAt = Elapsed;
                client.InventoryUseRepeats = 0;
                client.InventoryFloodUntil = 0;
                UseInventoryItem(client, item, target);
            }
            else
            {
                if (++client.InventoryUseRepeats >= 2 || client.InventoryFloodUntil > 0) client.InventoryFloodUntil = Elapsed + 2f;
                Log.Info($"Ignored a repeated inventory use of 0x{item:X16} from {character.Name}.");
            }
            // Whatever the use did, the game keeps an hourglass over the item until it is told the use is over. Styles A and
            // B re-create the item instead, and C is kept as it was, for comparison.
            if (client.EquipStyle is 'D' or 'E') client.Send(Script2002.ItemUsed(character.Id, item, target));
        }
        else if (!UseCorpseItem(client, item, target) && !UseShopItem(client, item, target) && !UseBenchItem(client, item, target))
        {
            if (_world?.Population.Actors.GetValueOrDefault(item) is { IsNpc: true } || _groundItems.ContainsKey(item) || _craftGround.ContainsKey(item) || IsChest(item))
            {
                // Finish the pending use even when the player is too far away, dead or still waiting.
                // A refusal used to leave the 2002 usage system holding the interaction open.
                try { UseWorldObject(client, item); }
                finally { client.Send(Script2002.ItemUsed(character.Id, item, target)); }
            }
            else UseWorldObject(client, item);
        }
    }
}
