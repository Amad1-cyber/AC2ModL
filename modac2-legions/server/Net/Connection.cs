// Adapted from AC2RE (https://github.com/tfarley/AC2RE), MIT License, Copyright (c) 2022 tfarley.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using AC2RE.Definitions;
using AC2RE.Utils;

namespace MODAC2.Server;

/// <summary>One client: sequence numbers, checksums, acks and resends.</summary>
internal sealed class Connection
{
    /// <summary>
    /// How often the game is told what has arrived (Networking grade 3: 0.5 s, was 2 s). The game keeps what it sent until it is told, and a
    /// 2-second wait to be told is a 2-second wait before its next window of messages can go (the fellowship panel's buttons, clicked and
    /// clicked again, reached the server six at a time on 1 December).
    /// </summary>
    private const float AckInterval = 0.5f;
    private const float TimeSyncInterval = 20.0f;

    private readonly byte[] _sendBuffer = new byte[NetPacket.MAX_SIZE];
    private readonly Dictionary<OrderingType, ushort> _orderingStamps = new();
    private readonly Queue<NetBlobFrag> _outgoingFrags = new();
    private readonly Dictionary<uint, NetPacket> _sent = new();
    private readonly Dictionary<uint, float> _sentAt = new();
    private float _nextResendCheck, _nextNackTime;

    private ISAAC? _outgoingIsaac;
    private uint _packetSeq;
    private uint _highestAckedSeq;
    private uint _blobSeq;
    private float _nextAckTime;
    private float _nextTimeSyncTime;

    public Connection(ushort id, uint connectionSeq, string account, IPEndPoint endpoint)
    {
        Id = id;
        ConnectionSeq = connectionSeq;
        Account = account;
        Endpoint = endpoint;
        Cookie = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
        OutgoingSeed = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
        IncomingSeed = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
    }

    public ushort Id { get; }
    public uint ConnectionSeq { get; }
    public string Account { get; }
    public IPEndPoint Endpoint { get; set; }
    public ulong Cookie { get; }
    public uint OutgoingSeed { get; }
    public uint IncomingSeed { get; }
    public bool Connected { get; private set; }
    public ReceiveWindow Received { get; } = new();
    public uint HighestReceivedSeq => Received.Contiguous;
    public float LastHeard { get; set; }
    public float? EchoLocalTime { get; set; }
    public float EchoServerTime { get; set; }
    public BlobQueue Incoming { get; } = new();
    public int OutstandingPackets => _sent.Count;
    /// <summary>Packets the game sent again that had already arrived (its retransmissions of what the server had not yet acknowledged), for the network report.</summary>
    public int DuplicatePackets { get; set; }
    public int MissingPackets => Received.Missing().Count;

    /// <summary>The character this client is playing, while in the world.</summary>
    public SavedCharacter? Playing { get; set; }

    public HashSet<uint> ReportedMessages { get; } = new();
    public SceneLifetimes SceneLifetimes { get; } = new();
    public ulong MusicInstrument { get; set; }
    public uint MusicBehavior { get; set; }
    public float NextMusic { get; set; }

    /// <summary>Data records the game has asked for (type, id), each logged once.</summary>
    public HashSet<(uint Type, uint Id)> ReportedDataRequests { get; } = new();
    /// <summary>This session's game asked for one of the armoury's headpiece records (0.4.77): it is sent bodies without them.</summary>
    public bool LacksHeadgear { get; set; }
    public HashSet<ulong> Visible { get; } = new();
    /// <summary>Objects the game said it does not have (ClientForceCreate, 2 December 2026): each logged once per session, and answered at most a few times a second.</summary>
    public HashSet<ulong> ReportedForceCreates { get; } = new();
    /// <summary>The position stamp of this player's moves as other players' games are told them (2 December 2026): one more with each move relayed, as a creature's (BroadcastCreaturePosition).</summary>
    public ushort RelayStamp { get; set; }
    /// <summary>Until when (server seconds) this player's game is in the air after a jump it reported (Networking grade 4): the position told to other players meanwhile carries no ground contact.</summary>
    public float AirborneUntil { get; set; }
    /// <summary>The position-pack flag words this game has sent (each noted once in the log), and how many of its jumps are noted.</summary>
    public HashSet<uint> PositionFlagsSeen { get; } = new();
    public int JumpsNoted { get; set; }
    public float NextForceCreateAnswer { get; set; }
    /// <summary>The last position message told about this player (server seconds) and the motion word it carried; the warm-up of a newly seen player (SceneGameplay.TickWarmups) goes by them.</summary>
    public float LastRelayAt { get; set; }
    public uint LastMotion { get; set; }
    /// <summary>Players this viewer has just been shown: each is told again where they stand a few times (Networking grade 4).</summary>
    public Dictionary<ulong, PositionWarmup> Warmups { get; } = new();
    public sealed class PositionWarmup { public int Left { get; set; } public float At { get; set; } }
    public ulong Target { get; set; }
    /// <summary>The last selection reported by the game, which may outlive the server's combat target after travel.</summary>
    public ulong ClientSelection { get; set; }
    /// <summary>What the game's examine panel shows (0 when cleared): it must not be taken from the scene under the open panel.</summary>
    public ulong Examined { get; set; }
    /// <summary>Until when (server seconds) the scene keeps objects it would take away: the old scene just after a relocation.</summary>
    public float KeepSceneUntil { get; set; }
    public bool SceneReady { get; set; }
    public bool SceneCompletionPending { get; set; }
    public bool ReleaseAfterMove { get; set; }
    public float CraftRecipesAt { get; set; }
    /// <summary>The Craft tab's registry (CraftRefresh) was sent this session: one skill's change may then be sent on its own.</summary>
    public bool CraftRegistrySent { get; set; }
    public HashSet<uint> SkillsShown { get; } = new();
    /// <summary>This character's friends were told it came online (its first arrival); they are told again when it leaves.</summary>
    public bool AnnouncedToFriends { get; set; }
    /// <summary>
    /// A death's inventory changes the player's own game hears of only after Resurrect (DeathDropsGameplay.FlushDeathChanges):
    /// the objects it loses, the items to send again, and whether to refresh the pack.
    /// </summary>
    public List<(ulong Id, ushort Instance)> PendingDeathRemovals { get; } = new();
    /// <summary>The worn pieces among them and the slot each was worn in: taken off in the game's own lists before they go (1.0.1).</summary>
    public List<(SavedItem Item, uint Slot)> PendingDeathWorn { get; } = new();
    public List<ulong> PendingDeathItems { get; } = new();
    public bool PendingDeathInitialize { get; set; }
    /// <summary>When a player logging off leaves the world, once the log-off animation has played (1.0.1); 0 when not logging off.</summary>
    public float ExitAt { get; set; }
    /// <summary>The fellowship the player belongs to (session state shared by its members), or null.</summary>
    public FellowshipGroup? Fellowship { get; set; }
    /// <summary>The profile selected in the Allegiance tab. Zero is the character's own profile.</summary>
    public ulong AllegianceProfileTarget { get; set; }
    /// <summary>The creature family a drunk slayer elixir is against and until when (SlayerGameplay.cs).</summary>
    public string SlayerFamily { get; set; } = "";
    public float SlayerUntil { get; set; }
    /// <summary>Until when the Warder of Cragstone's reward quickens the character's skills (CragstoneExcavation.cs).</summary>
    public float HasteUntil { get; set; }
    /// <summary>When the Legions game was last answered an allegiance query, and which one (the game re-asks at once after each answer; see QueryAllegiance).</summary>
    public float AllegianceAnsweredAt { get; set; } = -10f;
    public ulong AllegianceAnsweredTarget { get; set; } = ulong.MaxValue;
    public string? FellowshipName => Fellowship?.Name;

    /// <summary>How fast the player moves; moves no runner could make are refused (see GameServer.RefuseFastMoves).</summary>
    public MovementTracker Movement { get; set; } = new();

    /// <summary>Whether the player asked (<c>@movecheck</c>) to be told in chat about each move the check reports.</summary>
    public bool MovementReports { get; set; }
    public float NextRegionNotice { get; set; }
    public HashSet<string> ChatChannels { get; } = new(StringComparer.OrdinalIgnoreCase) { "general", "trade", "lfg" };
    /// <summary>Beneficial effects over time at work on the player (heals); they end at death or logout.</summary>
    private readonly List<ActiveEffect> _idleEffects = new();
    public List<ActiveEffect> Effects => Playing?.Effects ?? _idleEffects;
    public float EffectVelocity { get; set; } = 1;
    public float EffectAcceleration { get; set; } = 1;
    public float StunnedUntil { get; set; }
    /// <summary>Kingsland's rule against chained stuns: after a stun ends the player is immune to the next until this time (CreatureAfflictions.cs).</summary>
    public float StunImmuneUntil { get; set; }
    public float NextChannelMessage { get; set; }

    /// <summary>Until this time creatures do not start a fight with the player (it has just arrived: login, resurrection, recall, portal).</summary>
    public float ProtectedUntil { get; set; }

    /// <summary>
    /// How an equip is answered (<c>@equipstyle</c>), while the way the 2002 game wants it is being found out:
    /// 'A' destroy and re-create each changed item with a new lifetime stamp, the weapon leaving the hand first;
    /// 'B' the same with the weapon entering the hand first (the reference server's order);
    /// 'C' no destroy or re-create: the game's own request is answered as it was sent, plus an unequip answer for a replaced weapon;
    /// 'D' the game's own scripts move the items, answered in their order; 'E' (the default since 0.4.51) 'D' with the weapon's
    /// model put into the hand and taken out of it (<c>Physics__Parent</c>/<c>DeParent</c>).
    /// </summary>
    public char EquipStyle { get; set; } = 'E';
    /// <summary>
    /// The word count of the InvEquipDesc this player's game sends (<see cref="EquipmentRequest"/>): 19 for the Legions client until
    /// a request shows otherwise, 18 for the 2002 one. Every equip acknowledgement is written in the same layout.
    /// </summary>
    public int EquipWords { get; set; } = EquipmentRequest.LegionsWords;
    /// <summary>The client version the game gave at login ("7160" for Legions).</summary>
    public string ClientVersion { get; init; } = "";
    /// <summary>
    /// Whether this game is the Legions client (7160 and on, or a version that does not read as a number): its InvMoveDesc is AC2RE's
    /// 51 words, so the moves the server makes up for it (a double-clicked corpse, shop or bench item) are written in that layout
    /// (<see cref="Script2002.CorpsePickup"/>).
    /// </summary>
    public bool LegionsClient => !int.TryParse(ClientVersion, out var version) || version >= 7000;
    public bool Attacking { get; set; }
    /// <summary>The player was told their target is out of reach; the auto-attack waits for it (said once until it is back).</summary>
    public bool OutOfRangeSaid { get; set; }
    public float NextAttack { get; set; }
    /// <summary>Which of the species' auto-attacks the next basic attack is (in turn: three for magic, five for melee and missiles).</summary>
    public int AutoTurn { get; set; }
    public float NextPotionUse { get; set; }
    /// <summary>When each kind of Kingsland consumable (health, vigor, kit, meal) may be used again.</summary>
    public Dictionary<string, float> ConsumableReadyAt { get; } = new();
    /// <summary>A meal being digested: health and vigor every 2 seconds out of combat until <see cref="MealUntil"/>.</summary>
    public float MealUntil { get; set; }
    public uint MealAmount { get; set; }
    /// <summary>Regeneration's fractions of a point (Kingsland's curve: KingslandScale.Regain), kept from one tick to the next.</summary>
    public double HealthCarry, VigorCarry, MealHealthCarry, MealVigorCarry;
    public float NextEmote { get; set; }
    /// <summary>A level's light motes (CelebrationGameplay.cs): when they end (0: none).</summary>
    public float CelebrationEndsAt { get; set; }
    /// <summary>When the character last moved (a position report that changed where it stands).</summary>
    public float LastMovedAt { get; set; }
    public float NextScene { get; set; }
    /// <summary>
    /// The character object's visual ordering stamp: one sequence for every visual update about it (behaviours, modes, attack
    /// stories, its body, its public stats such as the level), as the object description's single "visual ordering stamp"
    /// field and AC2RE's <c>visualOrderStamp</c> have it. Every update that takes a number goes to everyone who sees the
    /// character, and a new viewer is given the current number in the object's description, so no one's sequence has a gap.
    /// (0.4.27-0.4.31 counted the level apart; once a fight had moved this sequence on, a level-up's number looked old to the
    /// game, the level stayed, and the experience bar stood full until the next login.)
    /// </summary>
    public ushort BehaviorStamp { get; set; }
    /// <summary>When to send the experience once more after a level-up, so the bar is redrawn against the new level (0: no).</summary>
    public float ExperienceAgainAt { get; set; }
    public uint CombatMode { get; set; } = 0x40000001;
    public Dictionary<ulong, int> NpcTopicIndex { get; } = new();
    public ulong ConversationNpc { get; set; }
    /// <summary>When each NPC last greeted this player, and when the next greeting may come (see GameServer.GreetNearby).</summary>
    public Dictionary<ulong, float> GreetedBy { get; } = new();
    public float NextGreeting { get; set; }
    public double ClientTime { get; set; }
    public ushort TeleportStamp { get; set; }
    public ushort ForceStamp { get; set; }
    public ushort PositionStamp { get; set; }
    public float WorldUseReadyAt { get; set; }
    /// <summary>When (server seconds) this login's character list goes out, after its title page (GameServer.TitleSeconds); 0: none waiting.</summary>
    public float CharacterListAt { get; set; }
    /// <summary>Until when a vault shard's vision is playing for this player (VaultShardGameplay): it is not started again meanwhile.</summary>
    public float VisionUntil { get; set; }
    /// <summary>The world object this player last used, so a second double-click on the same corpse re-sends its window instead of a refusal.</summary>
    public ulong LastWorldUse { get; set; }
    public ulong LastInventoryUse { get; set; }
    public float InventoryUseAt { get; set; }
    public int InventoryUseRepeats { get; set; }
    public float InventoryFloodUntil { get; set; }
    public ulong ShopActor { get; set; }
    /// <summary>The vendor whose stock is open in the loot window (ShopWindowGameplay.cs, 0.4.74), and the offers shown there by item.</summary>
    public ulong ShopWindowVendor { get; set; }
    /// <summary>The trade in the game's own trade window this player is in (TradeGameplay.cs), or null.</summary>
    public TradeSession? Trade { get; set; }
    /// <summary>The Beginner's Manual opens at this arrival (a new character's first, or the one that brought its manual).</summary>
    public bool ManualOnArrival { get; set; }
    /// <summary>The mining stone this player is swinging at (MiningGameplay.cs; 0: none), and when the swing ends.</summary>
    public ulong MiningStone { get; set; }
    public float MiningDoneAt { get; set; }
    /// <summary>When a swing at the trees ends (GatheringGameplay.cs; 0: none).</summary>
    public float ChopDoneAt { get; set; }
    public uint ChopLandblock { get; set; }
    /// <summary>What the vendor said as the window opened (its Quote title).</summary>
    public string ShopQuote { get; set; } = "";
    public Dictionary<ulong, (int Offer, SavedItem Shown)> ShopItems { get; } = new();
    /// <summary>The forge whose crafting bench is open in the loot window (CraftBenchWindow.cs, 0.4.91), its places (a tab: -1 - its index; a recipe: its id),
    /// the tab and page shown.</summary>
    public ulong BenchForge { get; set; }
    public WorldActor? RecipeBook { get; set; }
    public float RecipeBookOpenAt { get; set; }
    public Dictionary<ulong, (int Code, SavedItem Shown)> BenchItems { get; } = new();
    public int BenchTab { get; set; }
    public int BenchPage { get; set; }
    /// <summary>A development world's walk under way (WalkGameplay.cs): where to, how fast, and when the next step is due.</summary>
    /// <summary>Positions the game reported with the stamps of before a server move (a teleport, a put-back), set aside; many in a
    /// row would mean the game never took the move (the movement-jam investigation, 0.4.71).</summary>
    public int StaleMoves;
    public Placement? WalkTo { get; set; }
    public float WalkPace { get; set; }
    public float NextWalkStep { get; set; }
    public float ShopExpiresAt { get; set; }

    /// <summary>
    /// The container whose loot window this player's game has open (0: none), followed from the loot window calls that are sent
    /// (<see cref="Send"/>). The 2002 game crashed (ac2client+0x3F72D, its script VM calling a method of an object that is gone)
    /// some seconds after a corpse whose window was still open left its view: at 02:30 on 2026-11-29 after a recall, at 18:24
    /// after a death and Resurrect. Both corpses were empty, and the server closed only windows of corpses that still held the
    /// player's loot. Since 0.4.53 a window that is open is always closed before its container is destroyed.
    /// </summary>
    public ulong OpenLoot { get; private set; }

    /// <summary>
    /// The corpse items (0x8191…) this game was sent and not yet told to destroy (1.0.0 build 206). A corpse that comes back to life
    /// destroys only these, after its window is closed: until then it destroyed every item it held before the close, including items
    /// the game had never been sent ("does not have object 0x8191…", 4 December 15:30).
    /// </summary>
    public HashSet<ulong> LootItems { get; } = new();
    /// <summary>Corpse items taken, still in the game a few seconds for its late clicks, and when each goes (GameServer.TickTakenLoot).</summary>
    public Dictionary<ulong, float> LootDestroyAt { get; } = new();
    /// <summary>The corpse each of those was taken from: they go before it does (GameServer.RemoveCorpseLoot).</summary>
    public Dictionary<ulong, ulong> LootTakenFrom { get; } = new();
    /// <summary>Pack items used up, out of the game's pack list already, and when each one's object goes (GameServer.RemoveUsedItem).</summary>
    public Dictionary<ulong, (float At, ushort Instance)> UsedItemDestroyAt { get; } = new();
    /// <summary>The kit waiting for a click, and the selection and confirmation used by @salvage.</summary>
    public ulong ArmedSalvagingKit { get; set; }
    public float ArmedSalvagingUntil { get; set; }
    public ulong SalvagePick { get; set; }
    public ulong SalvageConfirm { get; set; }
    public float SalvageConfirmUntil { get; set; }

    /// <summary>A development world started with <c>--log-chat</c>: every chat line a player is sent goes to the log too.</summary>
    public static bool LogChat { get; set; }

    /// <summary>
    /// The scene the game had is gone (world entry or exit): no object of it is shown any more, and no loot window is open on one.
    /// </summary>
    public void ForgetScene() { Visible.Clear(); OpenLoot = 0; LootItems.Clear(); LootDestroyAt.Clear(); LootTakenFrom.Clear(); UsedItemDestroyAt.Clear(); ClientSelection = 0; Examined = 0; }

    /// <summary>Loot window calls not sent because the game no longer had their container (logged once per container).</summary>
    private readonly HashSet<ulong> _skippedLootCalls = new();

    private const uint CallMessage = 0x10066, DestroyMessage = 0x100C2, OpenedLootCall = 0x820E005D, ClosedLootCall = 0x820E0060;

    public void Connect()
    {
        Connected = true;
        _outgoingIsaac = new ISAAC(OutgoingSeed);
        _packetSeq = 1;
    }

    /// <summary>Ordered messages restart their numbering when a character enters the world.</summary>
    public void ResetOrdering() => _orderingStamps.Clear();

    public void Send(INetMessage msg)
    {
        if (LogChat && msg is RawMessage { Text: { } said }) Log.Info($"Chat to {Playing?.Name ?? "a login"}: {said.TrimEnd()}");
        var buffer = new MemoryStream();
        using (var data = new AC2Writer(buffer))
        {
            data.WriteEnum(msg.opcode);
            msg.write(data);
        }

        var payload = SceneLifetimes.Rewrite(buffer.ToArray());
        if (payload.Length == 0) return;
        if (OpenLoot != 0 && payload.Length >= 12 && BitConverter.ToUInt32(payload, 0) == DestroyMessage && BitConverter.ToUInt64(payload, 4) == OpenLoot)
            Send(Script2002.ClosedLoot(OpenLoot)); // the window goes first, then its container (clears OpenLoot)
        else if (payload.Length >= 24 && BitConverter.ToUInt32(payload, 0) == CallMessage &&
                 BitConverter.ToUInt32(payload, 4) is OpenedLootCall or ClosedLootCall)
        {
            // Both calls end with the container's identity (Script2002.OpenedLoot, ClosedLoot).
            var container = BitConverter.ToUInt64(payload, payload.Length - 8);
            // The game's handlers (CInventorySystem::CloseContainer_Done, WM_Inventory 0x60 by way of CPlayer fn 0x21, and the
            // open one) look the container up by its id and call a method of it (gmEntity fn 0xAD, its name). An object taken from
            // the game's scene a moment before is still found there, freed, and that call crashed the game (ac2client.exe+0x3F72D:
            // 30 November 12:54, an @tp six seconds after Resurrect closed the window of the player's own death corpse, which had
            // just left the view). Such a call is never sent: only for a container the game shows, or the window that is open (it
            // goes just before its container's destroy, above).
            if (!Visible.Contains(container) && container != OpenLoot)
            {
                if (_skippedLootCalls.Add(container))
                    Log.Info($"{Playing?.Name}: a loot window call for 0x{container:X16} was not sent (the game no longer has that object).");
                return;
            }
            if (BitConverter.ToUInt32(payload, 4) == OpenedLootCall) OpenLoot = container;
            else if (container == OpenLoot) OpenLoot = 0;
        }
        _orderingStamps.TryGetValue(msg.orderingType, out var stamp);
        stamp++;
        var blob = new NetBlob
        {
            blobId = new(msg.blobFlags, msg.orderingType, stamp, _blobSeq),
            queueId = msg.queueId,
            payload = payload
        };
        blob.fragmentize();
        foreach (var frag in blob.frags.Values)
            _outgoingFrags.Enqueue(frag);

        _orderingStamps[msg.orderingType] = stamp;
        _blobSeq++;
    }

    public void Flush(Socket socket, double serverTime, float elapsed)
    {
        if (Connected && elapsed >= _nextResendCheck)
        {
            _nextResendCheck = elapsed + 0.5f;
            foreach (var seq in _sent.Keys.Where(s => elapsed - _sentAt.GetValueOrDefault(s) >= 2).Take(16).ToArray())
            { Resend(socket, seq); _sentAt[seq] = elapsed; }
        }
        if (Connected && elapsed >= _nextNackTime && Received.Missing() is { Count: > 0 } missing)
        {
            _nextNackTime = elapsed + 0.5f;
            SendPacket(socket, serverTime, elapsed, new NetPacket { nacksHeader = missing });
        }
        while (Connected && (EchoLocalTime is not null || elapsed > _nextAckTime ||
                             elapsed > _nextTimeSyncTime || _outgoingFrags.Count > 0))
        {
            SendPacket(socket, serverTime, elapsed, new NetPacket());
        }
    }

    public void SendPacket(Socket socket, double serverTime, float elapsed, NetPacket packet)
    {
        packet.recipientId = Id;
        packet.interval = (ushort)elapsed;
        packet.iteration = 1;

        if (Connected)
        {
            packet.flags |= NetPacket.Flag.ENCRYPTED_CHECKSUM;
            // Reserve optional headers already carried by a NACK/disconnect packet before packing fragments.
            var remaining = NetPacket.MAX_SIZE - 20 - (packet.nacksHeader is { } nacks ? 4 + nacks.Count * 4 : 0)
                - (packet.disconnectErrorHeader is not null ? 8 : 0);

            if (_outgoingFrags.Count > 0)
            {
                packet.flags |= NetPacket.Flag.FRAGMENTS;
                while (_outgoingFrags.TryPeek(out var frag) && remaining >= frag.fragSize)
                {
                    packet.frags.Add(_outgoingFrags.Dequeue());
                    remaining -= frag.fragSize;
                }
            }

            if (remaining > 4 && elapsed > _nextAckTime)
            {
                packet.ackHeader = HighestReceivedSeq;
                _nextAckTime = elapsed + AckInterval;
                remaining -= 4;
            }
            if (remaining > 8 && elapsed > _nextTimeSyncTime)
            {
                packet.timeSyncHeader = serverTime;
                _nextTimeSyncTime = elapsed + TimeSyncInterval;
                remaining -= 8;
            }
            if (remaining > 8 && EchoLocalTime is { } localTime)
            {
                packet.echoResponseHeader = new() { localTime = localTime, holdingTime = Math.Max(0, elapsed - EchoServerTime) };
                EchoLocalTime = null;
            }

            // A bare ack keeps the current sequence number and an unencrypted checksum.
            if (packet.flags == (NetPacket.Flag.PAK | NetPacket.Flag.ENCRYPTED_CHECKSUM))
                packet.flags &= ~NetPacket.Flag.ENCRYPTED_CHECKSUM;
            else
                packet.seq = ++_packetSeq;
        }

        if (packet.seq == 0)
            packet.seq = _packetSeq;
        if (packet.flags.HasFlag(NetPacket.Flag.ENCRYPTED_CHECKSUM))
        {
            if (_sent.Count >= 8192) throw new InvalidDataException("Client is not acknowledging reliable traffic.");
            _sent[packet.seq] = packet;
            _sentAt[packet.seq] = elapsed;
        }

        Write(socket, packet);
    }

    public void Acknowledge(uint seq)
    {
        if (seq > _packetSeq || seq <= _highestAckedSeq) return;
        foreach (var key in _sent.Keys.Where(s => s <= seq).ToArray())
        { _sent.Remove(key); _sentAt.Remove(key); }
        _highestAckedSeq = seq;
    }

    public void Resend(Socket socket, uint seq)
    {
        if (!_sent.TryGetValue(seq, out var packet)) return;
        packet.flags |= NetPacket.Flag.RETRANSMITTING;
        Write(socket, packet);
    }

    private void Write(Socket socket, NetPacket packet)
    {
        using var data = new AC2Writer(new MemoryStream(_sendBuffer));
        packet.writeHeader(data);
        var headerChecksum = AC2Crypto.calcChecksum(_sendBuffer, 0, data.BaseStream.Position, true);

        var contentStart = data.BaseStream.Position;
        uint contentChecksum = 0;
        packet.writeOptionalHeaders(data, _sendBuffer, ref contentChecksum);

        if (packet.flags.HasFlag(NetPacket.Flag.FRAGMENTS))
        {
            foreach (var frag in packet.frags)
            {
                var start = data.BaseStream.Position;
                frag.writeHeader(data);
                contentChecksum += AC2Crypto.calcChecksum(_sendBuffer, start, data.BaseStream.Position - start, true);

                start = data.BaseStream.Position;
                frag.writePayload(data);
                contentChecksum += AC2Crypto.calcChecksum(_sendBuffer, start, data.BaseStream.Position - start, true);
            }
        }

        if (packet.flags.HasFlag(NetPacket.Flag.ENCRYPTED_CHECKSUM))
        {
            if (!packet.hasIsaacXor)
            {
                packet.isaacXor = _outgoingIsaac!.next();
                packet.hasIsaacXor = true;
            }
            contentChecksum ^= packet.isaacXor;
        }

        var length = (int)data.BaseStream.Position;
        var contentLength = (ushort)(length - contentStart);
        BitConverter.GetBytes(contentLength).CopyTo(_sendBuffer, 16);
        headerChecksum += contentLength;
        BitConverter.GetBytes(headerChecksum + contentChecksum).CopyTo(_sendBuffer, 8);

        socket.SendTo(_sendBuffer, length, SocketFlags.None, Endpoint);
    }
}
