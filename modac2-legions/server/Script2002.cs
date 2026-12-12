// SPDX-License-Identifier: AGPL-3.0-only
// PackBuffer framing follows Pyrealium's script.rs/ui.rs. The 6330 layouts below
// were recovered from this client's WLib function bodies and default WStates.
using AC2RE.Definitions;
using HeldAnchor = AC2RE.Definitions.HoldingLocation;

namespace MODAC2.Server;

internal static class Script2002
{
    internal sealed record Heap(uint Kind, uint[] Native, (uint Value, byte Tag)[] Fields);
    internal static Heap Native(uint kind, params uint[] values) => new(0xFFFF0000 | kind, values, []);
    internal static Heap Object(uint package, params (uint, byte)[] fields) => new(package << 16, [], fields);
    internal static (uint, byte) Int(uint value) => (value, 2);
    internal static (uint, byte) Ref(uint value) => (value, 1);
    internal const uint Null = uint.MaxValue;

    internal static byte[] Build(Action<AC2Writer> write)
    {
        using var buffer = new MemoryStream();
        using var data = new AC2Writer(buffer);
        write(data);
        return buffer.ToArray();
    }

    internal static void Integer(AC2Writer data, uint value) { data.Write(1u); data.Write(value); }
    internal static void Identity(AC2Writer data, ulong value) { data.Write(2u); data.Write(value); }
    internal static void Graph(AC2Writer data, params Heap[] objects)
    {
        data.Write(5u);
        data.Write((uint)objects.Length);
        for (uint i = 1; i <= objects.Length; i++) data.Write(i);
        foreach (var obj in objects)
        {
            data.Write(0x44000100u);
            data.Write(0u);
            data.Write(obj.Kind);
            foreach (var value in obj.Native) data.Write(value);
            data.Write((uint)obj.Fields.Length);
            foreach (var (value, _) in obj.Fields) data.Write(value);
            foreach (var (_, tag) in obj.Fields) data.Write(tag);
            data.Align(4);
        }
    }

    /// <summary>The game's own message window (WM_Player::PostCEvt_DisplayMessage, 0x82120024: topmost, the text).</summary>
    internal static RawMessage MessageWindow(string text, bool topmost = true) =>
        Call(0x82120024, Build(data => { Integer(data, topmost ? 1u : 0u); Text(data, text); }));

    internal static RawMessage Call(uint function, byte[] arguments) =>
        new(0x10066, OrderingType.PRIVATE_ORDERED, Build(data =>
        {
            data.Write(function); data.Write((uint)arguments.Length); data.Write(arguments);
        }));

    internal static void Text(AC2Writer data, string text)
    {
        foreach (var word in new uint[] { 5, 1, 1, 0x44000100, 0, 0xFFFF006A }) data.Write(word);
        new StringInfo(text).write(data);
        data.Write(0u);
    }

    /// <summary>
    /// A line in the chat window (kind: the text category the chat panes filter on). The 2002 game prints the text exactly as
    /// sent, without a line break of its own, so every line ends with one (your screenshot: "…the conversation.Wait a moment…"
    /// ran into each other).
    /// </summary>
    internal static RawMessage Chat(string text, uint kind = 1)
    {
        // The Legions client's text arrives as AC2RE's own world sends it: the net message Admin::DisplayStringInfo (0x000100C6), the text type
        // and then the StringInfo, not the script event the 2002 game took (WM_Communication 0x82050011), which the Legions chat window never drew.
        // The 2002 default kind 1 is Error in the Legions flags; plain text is Standard (8). The other kinds (2 combat, 8 standard, 0x10 say,
        // 0x20 tell) are the same flags in both.
        var type = kind == 1 ? 8u : kind;
        var message = new RawMessage(0x000100C6, OrderingType.UNORDERED, Build(data => { data.Write(type); new StringInfo(text.EndsWith('\n') ? text : text + "\n").write(data); }));
        message.Text = text; // for a development world's chat log (--log-chat)
        return message;
    }

    /// <summary>
    /// The chat channels the world offers (WM_Communication::PostCEvt_RefreshChannels, 0x8205001E; AC2RE RefreshChannelsCEvt): an ARHash of
    /// text type to ChannelData (package 0x2023: room creation pending, type, region, room, available, faction, the name as a WPString).
    /// The reference world sends it last at every world entry; the Legions chat window has no channel to route a line to before it.
    /// Objects: the hash is 1, the channels follow, then their names.
    /// </summary>
    internal static RawMessage RefreshChannels()
    {
        (uint Type, string Name)[] channels = [(0x80000, "General"), (0x100000, "Trade"), (0x200000, "Region"), (0x400000, "Faction"), (0x1000000, "PvP")];
        var hash = new List<uint> { TableHeader(channels.Length) };
        var objects = new List<Heap> { null! };
        for (var i = 0; i < channels.Length; i++)
        {
            hash.Add(channels[i].Type); hash.Add((uint)(2 + i));
            objects.Add(Object(0x2023, Int(1), Int(channels[i].Type), Int(0), Int((uint)(i + 1)), Int(1), Int(0), Ref((uint)(2 + channels.Length + i))));
        }
        objects[0] = Native(0x11, hash.ToArray());
        foreach (var (_, name) in channels)
        {
            var bytes = Build(data => data.Write(name, System.Text.Encoding.Unicode));
            objects.Add(Native(0x76, Enumerable.Range(0, bytes.Length / 4).Select(i => BitConverter.ToUInt32(bytes, i * 4)).ToArray()));
        }
        return Call(0x8205001E, Build(data => Graph(data, objects.ToArray())));
    }

    /// <summary>
    /// The Legions client's say and tell requests begin with the chat flags (WM_Communication SendSEvt_Say: an Integer, then the
    /// StringInfo; AC2RE SaySEvt, TellSEvt). The 2002 client's began with the StringInfo (tag 5), so a leading Integer (tag 1) is skipped.
    /// </summary>
    internal static void SkipChatFlags(AC2Reader data)
    {
        if (data.BaseStream.Length - data.BaseStream.Position < 8) return;
        var start = data.BaseStream.Position;
        if (data.ReadUInt32() == 1) data.ReadUInt32(); else data.BaseStream.Position = start;
    }

    internal static string ReadText(AC2Reader data)
    {
        void Expect(uint word) { if (data.ReadUInt32() != word) throw new InvalidDataException("Invalid chat argument."); }
        Expect(5); Expect(1);
        if (data.ReadUInt32() == Null) throw new InvalidDataException("Null chat text.");
        Expect(0x44000100); Expect(0); Expect(0xFFFF006A);
        // Restrict to a literal StringInfo; no arbitrary object graph or substitutions.
        Expect(0); Expect(0);
        if (data.ReadUInt16() != 0 || data.ReadUInt16() != 1) throw new InvalidDataException("Chat must be literal text.");
        var count = data.ReadUInt16();
        if (count is 0 or > 512 || data.BaseStream.Length - data.BaseStream.Position < count * 2 + 4)
            throw new InvalidDataException("Invalid chat length.");
        var bytes = data.ReadBytes(count * 2);
        AC2Crypto.decrypt(bytes, 0, bytes.Length);
        var text = System.Text.Encoding.Unicode.GetString(bytes);
        data.Align(4); Expect(0);
        if (text.Any(char.IsControl)) throw new InvalidDataException("Invalid chat characters.");
        return text;
    }

    /// <summary>
    /// The first word of a hash or dictionary in the game's wire form: the number of entries (low half) and the number of buckets
    /// the game builds its table with (high half). Every hash carries one, an empty one too: AC2RE's writer sends at least 0x800 and
    /// notes "the client may crash if this table size value is too small", and the Legions client's pack, equipment and chat panes
    /// stayed empty with tables sent with a size of 0 while the skills (size 0x200, as every table of the game's own server) showed.
    /// Its top byte is a size index: the client's table has a prime number of buckets, 47 at index 2 (and 191 at index 4), and a key's
    /// bucket is the key modulo that prime. Write a table's entries in BucketOrder: the client keeps only the last run of each bucket's
    /// entries, so a bucket whose entries are not side by side loses all but the last of them. The Craft tab's 866 recipes sent in
    /// number order lost nearly all (10 December 2026, the Craft-tab lab: with index 2 every subject was empty; with index 4 Surveying
    /// showed exactly the 5 of its 78 recipes this rule leaves).
    /// </summary>
    internal static uint TableHeader(int count) => 0x02000000u | (uint)count;

    /// <summary>The buckets of a table sent with TableHeader (size index 2).</summary>
    internal const uint TableBuckets = 47;

    /// <summary>
    /// The order to write a table's entries in (the positions of <paramref name="keys"/>): by bucket, each bucket's entries together.
    /// </summary>
    internal static IEnumerable<int> BucketOrder(IReadOnlyList<uint> keys) =>
        Enumerable.Range(0, keys.Count).OrderBy(i => keys[i] % TableBuckets).ThenBy(i => keys[i]);

    /// <summary>A 64-bit field takes two words (the second one's tag is the uninitialised 0xCD, as in the game's own data).</summary>
    internal static (uint, byte)[] Long(ulong value) => [((uint)value, 0x82), ((uint)(value >> 32), 0xCD)];

    /// <summary>A double takes two words, low then high.</summary>
    internal static (uint, byte)[] Real(double value)
    {
        var bits = BitConverter.DoubleToUInt64Bits(value);
        return [((uint)bits, 0xC3), ((uint)(bits >> 32), 0xCD)];
    }

    /// <summary>
    /// The Legions client's SkillInfo (package 0x231, 15 words: AC2RE SkillInfo): the time it was last used, the level the server worked
    /// out, the time that was worked out, the experience allocated (64 bits), the flags (1 trained, 2 personally untrainable, 16 cannot
    /// be raised, 32 has a last-used time), the time it was granted, the trained children and dependents, what it cost when learned, an
    /// override and the skill. The 2002 client's was 10 words (the level was worked out from the experience, with no cached level or
    /// time and a 32-bit experience), and the Legions client refuses an object whose size is not its own, so the Skills window stayed empty.
    /// </summary>
    internal static Heap SkillInfoObject(uint id, uint rank, ulong spent, uint flags, double lastUsed, uint cost) =>
        Object(0x231, [.. Real(lastUsed), Int(rank), .. Real(-1), .. Long(spent), Int(flags), .. Real(-1),
            Int(0), Int(0), Int(cost), Int(0), Int(id)]);

    /// <summary>
    /// The skill repository as the Legions client reads it (package 0x233, 8 words: AC2RE SkillRepository): the skill credits, the
    /// experience still to earn before the skill being untrained is gone (64 bits), the hero skill credits, the perk types (a hash,
    /// empty), the skill being untrained, the categories (a hash, empty) and the skills (a hash of the skill to its SkillInfo).
    /// </summary>
    internal static void WriteSkills(AC2Writer data, SavedCharacter character)
    {
        var skills = character.Skills.OrderBy(p => p.Key % 47).ThenBy(p => p.Key).ToArray();
        var table = new List<uint> { TableHeader(skills.Length) };
        for (var i = 0; i < skills.Length; i++) { table.Add(skills[i].Key); table.Add((uint)i + 5); }
        // The skill being untrained and the experience still to earn before that finishes (the client shows both).
        var untraining = character.UntrainingSkill;
        var untrainingXp = untraining == 0 ? 0ul : character.SkillExperience.GetValueOrDefault(untraining);
        var objects = new List<Heap>
        {
            Object(0x233, [Int(character.SkillCredits), .. Long(untrainingXp), Int(0), Ref(2), Int(untraining), Ref(3), Ref(4)]),
            Native(0x01, TableHeader(0)), // perk types: AAHash, empty
            Native(0x01, TableHeader(0)), // categories: AAHash, empty
            Native(0x11, table.ToArray())
        };
        foreach (var (id, rank) in skills)
            objects.Add(SkillInfoObject(id, rank, character.SkillExperience.GetValueOrDefault(id), 1, -1, 0));
        Graph(data, objects.ToArray());
    }

    internal static RawMessage Skills(SavedCharacter character)
    {
        character.SkillDisplayNeedsRefresh = true;
        return Call(0x8214000E, Build(data => WriteSkills(data, character)));
    }

    /// <summary>EXPERIMENT (MODAC2_EXP=n_acts,n_quests,...): replaces one argument of the session start with an empty list, to find which one the client refuses.</summary>
    private static void Arg(AC2Writer data, string name, Action real)
    {
        var start = data.BaseStream.Position;
        if (Experiment.Has("null_" + name)) { data.Write(5u); data.Write(0u); }   // a null reference: a graph of no objects
        else if (Experiment.Has("n_" + name)) Graph(data, Native(0x3B, 0)); else real();
        if (Experiment.Has("sizes")) Log.Info($"session start argument {name}: {data.BaseStream.Position - start} bytes");
    }

    internal static RawMessage Initialize(SavedCharacter character) => Call(0x82120027, Build(data =>
    {
        character.SkillDisplayNeedsRefresh = true;
        Integer(data, Experiment.Has("gold") ? 7777u : character.Gold);
        Arg(data, "acts", () => Graph(data, ActRegistry(character)));
        Arg(data, "quests", () => QuestJournalWire.List(data, character));
        Arg(data, "opts", () => Graph(data, Native(0x9B, OptionsWords(character))));
        Arg(data, "skills", () => WriteSkills(data, character));
        // The effect registry (package 0x14F, 14 words in the Legions client: AC2RE EffectRegistry). The server never put the effects
        // here (they go out as they are applied); like AC2RE's own server it sends the three hashes the game reads empty and the rest null.
        Arg(data, "fx", () => Graph(data, Object(0x14F, [Ref(Null), Ref(2), Ref(Null), Int(0), Ref(3), .. Real(0), Ref(Null), Ref(Null), Int(0),
                Ref(Null), Ref(Null), Ref(Null), Ref(4)]),
            Native(0x01, TableHeader(0)), Native(0x11, TableHeader(0)), Native(0x01, TableHeader(0))));
        // The rest is the Legions client's inventory (AC2RE HandleCharacterSessionStart): the locations that hold something, what is
        // worn by location and by id, the pack's segments (its size and what is in it, then three bags the game's Inventory window has
        // tabs for), the containers carried (none) and the ids of what the pack holds.
        WriteEquipment(data, character);
        WriteContents(data, character);
        Integer(data, 1); Integer(data, 0);
    }));

    /// <summary>The equipment: the locations that hold something, then what is worn by location and by id (WM_Inventory 0x5F's three values, and arguments 7-9 of the session start).</summary>
    private static void WriteEquipment(AC2Writer data, SavedCharacter character)
    {
        var worn = character.Items.Where(i => i.Equipped != 0).ToArray();
        Integer(data, worn.Aggregate(0u, (all, item) => all | item.Equipped));
        Arg(data, "byloc", () => InventoryMap(data, worn, byLocation: true));
        Arg(data, "byid", () => InventoryMap(data, worn, byLocation: false));
    }

    /// <summary>The pack: its segments, the containers carried and the ids it holds (WM_Inventory 0x53's three values, and arguments 10-12 of the session start).</summary>
    private static void WriteContents(AC2Writer data, SavedCharacter character)
    {
        var bag = character.Items.Where(i => i.Equipped == 0).ToArray();
        Arg(data, "seg", () =>
        {
            if (Experiment.Has("noseg")) Graph(data, Native(0x65, 0));
            else Graph(data, Native(0x65, 4, 2, 3, 4, 5),
                Object(0x24A7, Int(Experiment.Has("cap78") ? 42u : (uint)Backpack.Capacity), Int((uint)bag.Length)),
                Object(0x24A7, Int(12), Int(0)), Object(0x24A7, Int(12), Int(0)), Object(0x24A7, Int(12), Int(0)));
        });
        Arg(data, "packs", () => Graph(data, Native(0x3B, 0)));
        Arg(data, "items", () => Graph(data, Native(0x3B, new uint[] { (uint)bag.Length }.Concat(bag.SelectMany(i => new uint[] { (uint)i.Id, (uint)(i.Id >> 32) })).ToArray())));
    }

    /// <summary>WM_Inventory 0x5F resets the worn slots and their item profiles.</summary>
    internal static RawMessage EquipmentEvent(SavedCharacter character) => Call(0x820E005F, Build(data => WriteEquipment(data, character)));

    /// <summary>EXPERIMENT: WM_Inventory 0x53, the pack's contents on its own (CPlayer 0x37 -> CInventorySystem 0x1A).</summary>
    internal static RawMessage ContentsEvent(SavedCharacter character) => Call(0x820E0053, Build(data => WriteContents(data, character)));

    /// <summary>
    /// The act registry (package 0x1A4, AC2RE's ActRegistry: the viewing-protection effect, then a hash of act to its list of
    /// scenes): the Story scenes the character has earned, by act, so the Quest panel's Story page lists them checked at every
    /// session start (0.4.64). Empty, it is the object this server always sent.
    /// </summary>
    internal static Heap[] ActRegistry(SavedCharacter character)
    {
        var acts = character.StoryScenes.Where(s => VaultShards.ActOf(s).Act != 0).Distinct()
            .GroupBy(s => VaultShards.ActOf(s).Act).OrderBy(g => g.Key).ToList();
        var table = new List<uint> { TableHeader(acts.Count) };
        for (var i = 0; i < acts.Count; i++) { table.Add(acts[i].Key); table.Add((uint)i + 3); }
        var heaps = new List<Heap> { Object(0x1A4, Int(0), Ref(2)), Native(0x11, table.ToArray()) };
        foreach (var act in acts) heaps.Add(Native(0x0A, new uint[] { (uint)act.Count() }.Concat(act.OrderBy(s => s)).ToArray()));
        return heaps.ToArray();
    }

    /// <summary>The three basic attack skills of a species, which a new character's quickslot bar starts with.</summary>
    internal static uint[] StarterSkills(SpeciesType species) => LegionsStarters.Techniques(species) is { Length: > 0 } t ? t : [0x2CC, 0x316, 0x2A0];

    public const int HotbarSlots = 100;

    /// <summary>
    /// What the quickslot bar holds in <paramref name="slot"/>: the saved shortcut, or, until the player has changed the bar,
    /// the species' basic attacks in the first slots.
    /// </summary>
    internal static SavedShortcut? ShortcutIn(SavedCharacter character, uint slot)
    {
        if (character.HotbarCustomized) return character.Hotbar.GetValueOrDefault(slot);
        var starters = StarterSkills(character.Species);
        return slot < starters.Length ? new SavedShortcut { Kind = SavedShortcut.Skill, Value = starters[slot] } : null;
    }

    /// <summary>
    /// The 2002 GameplayOptionsProfile (native 0x9B) as the client reads it (ac2client.exe 0x594CF0): a 64-bit mask, then
    /// the parts its bits name, in bit order. Bit 0x02 is the quickslot array (a count, then one entry per slot: 0 for empty,
    /// 0x40000001 and a skill id, 0x40000002 and the item's two id words, 0x40000004 and a value), bit 0x04 the number of
    /// quickslot rows (the client's own default is 0), bit 0x10 the saved window and HUD layout (UiLayout.cs; read at 0x594DFA),
    /// bit 0x20 the radar categories (without them the radar shows nothing).
    /// </summary>
    /// <summary>The game's option flags for a character that has not chosen its own: damage numbers over the one hit, for your
    /// own blows and others' (GameplayOptionsProfile GOP_SHOW_DAMAGE_TEXT 0x04 | GOP_SHOW_DAMAGE_OTHER 0x08), and accepting
    /// allegiance, fellowship and trade requests (<see cref="AcceptOptions"/>).</summary>
    internal const uint DefaultGameOptions = 0x04 | 0x08 | AcceptOptions;

    /// <summary>
    /// GOP_ACCEPT_ALLEGIENCE 0x40, GOP_ACCEPT_FELLOWSHIP 0x80 and GOP_ACCEPT_TRADE 0x100 (0.4.74). Off, the game turns those requests
    /// away by itself: told a trade was registered, it closes it at once (TradeSystem 0x48 asks CPlayer 0x59, which reads the
    /// option; the real-game check of 1 December: the trade window never showed). Until 0.4.74 the default left them off, and the
    /// game kept that off in every character's saved options, so a character saved before then gets them once
    /// (SavedCharacter.OptionsVersion); one turned off in the game's Options afterwards stays off.
    /// </summary>
    internal const uint AcceptOptions = 0x40 | 0x80 | 0x100;

    internal static uint[] OptionsWords(SavedCharacter character)
    {
        var layout = character.UiLayout.Count > 0 || Environment.GetEnvironmentVariable("MODAC2_DIAG_OPEN_WINDOWS") is { Length: > 0 };
        // The Legions profile's content flags (AC2RE GameplayOptionsProfile): 0x02 the shortcut array, 0x08 the damage-text range, 0x1000
        // the shortcut height (rows), 0x10 the window layout, 0x20 the radar, 0x40 the chat filters, 0x80 the option bits. The 2002
        // client's 0x04 was its shortcut rows; the Legions client's 0x04 is which shortcut bar is shown, and the rows are 0x1000.
        // And the chat settings AC2RE's own world sends with them: 0x100 the font colours, 0x200 the sizes, 0x400 which text pops up a
        // window, 0x2000 which channel each chat window talks on.
        var words = new List<uint> { 0x02 | 0x08 | 0x1000 | (layout ? 0x10u : 0) | 0x20 | 0x40 | 0x80 | 0x100 | 0x200 | 0x400 | 0x2000, 0, (uint)HotbarSlots };
        for (uint slot = 0; slot < HotbarSlots; slot++)
        {
            switch (ShortcutIn(character, slot))
            {
                case { Kind: SavedShortcut.Item } item: words.Add(item.Kind); words.Add((uint)item.Value); words.Add((uint)(item.Value >> 32)); break;
                case { } other: words.Add(other.Kind); words.Add((uint)other.Value); break;
                default: words.Add(0); break;
            }
        }
        words.Add(1);    // one row of quickslots (0x1000: what the Legions game reports back as its own shortcut height)
        words.Add(BitConverter.SingleToUInt32Bits(1f)); // 0x08: the range other players' damage numbers show in (the game's own 1.0)
        // Bit 0x10 comes before the radar (bit 0x20); the Compass is open unless the character turned it off (@compass off).
        if (layout) words.AddRange(UiLayout.Words(character.UiLayout, !character.CompassOff));
        words.Add(0xFFFFFFFF); // every radar category (what the Legions game reports back as its own mask)
        // The 6330 decoder at 0x594E3E reads FILTER_HASH into GameplayOptionsProfile+0x5C.
        // An absent/empty filter map leaves the four chat panes without any text categories.
        // Pane ids are zero based; the buttons in the game are labelled 1 through 4. Each pane shows the text categories its
        // mask names (TextType: Error 1, Combat 2, Admin 4, Standard 8, Say 0x10, Tell 0x20, Emote 0x40, Log 0x80,
        // Broadcast 0x100, Fellowship 0x10000, Allegiance 0x20000, ChatEntry 0x40000, the channels 0x80000-0x400000).
        // Since 0.4.33 (your "message box not to clutter"): tab 1 everything but the blow-by-blow combat lines, tab 2 the
        // combat log, tab 3 conversation and channels only, tab 4 everything. The damage itself floats over the target.
        const uint Combat = 0x2, Log = 0x80, Conversation = 0x10 | 0x20 | 0x40 | 0x10000 | 0x20000 | 0x40000 | 0x80000 | 0x100000 | 0x200000 | 0x400000;
        words.Add(TableHeader(4));
        // Broadcast text (0x100) shows in every tab (0.4.61: a vault shard's vision, your "the shard is ... not use-able").
        const uint Broadcast = 0x100;
        // The Legions game numbers the panes 1 to 4 (AC2RE's own world sends 1..4), not 0 to 3 as the 2002 one did: sent from 0, pane 4 had
        // no categories at all and the others showed the wrong ones.
        foreach (var (pane, mask) in new (uint, uint)[] { (1, uint.MaxValue & ~(Combat | Log)), (2, Combat | Log | Broadcast), (3, Conversation | Broadcast), (4, uint.MaxValue) })
        { words.Add(pane); words.Add(mask); }
        // Bit 0x80, the game's own option flags (0.4.67, your "add accurate damage floating numbers"): the 2002 reader sets them to
        // 0 at every login (ac2client.exe 0x594D14) and reads them only from this part (0x594E77, into +0x78), so without it the
        // game never showed the numbers floating over the one hit (GOP_SHOW_DAMAGE_TEXT 0x04, and others' blows 0x08). The
        // player's own choice from the game's Options comes back (GameOptions, from its settings upload 0x8212000C).
        // GOP_HAS_BEEN_VERSIONED (0x80000000): the profile is complete, so the game does not bring it up to date itself (what the game's
        // own upload carries back, 0x800003F5).
        words.Add((character.GameOptions ?? DefaultGameOptions) | (character.OptionsVersion < 1 ? AcceptOptions : 0) | 0x80000000);
        // The Legions client (7160) reads the profile's version right after the bit field, always (AC2RE GameplayOptionsProfile: the 2002
        // client has no such word, so every later part of the login message came out one word early and the Skills window, the pack, the
        // equipment and the quickslot bar all arrived empty). The latest version (6), as AC2RE's own world sends it, with the chat colours,
        // sizes, channels and pop-ups below.
        words.Add(6);
        // The text types the chat settings name (AC2RE TextType) with the colour AC2RE's world gives each (an index into the game's palette).
        var kinds = new (uint Type, uint Colour)[]
        {
            (0x1, 0), (0x2, 1), (0x4, 2), (0x8, 3), (0x10, 4), (0x20, 5), (0x40, 6), (0x80, 4), (0x100, 9), (0x10000, 7), (0x20000, 8),
            (0x40000, 4), (0x80000, 4), (0x100000, 4), (0x200000, 4), (0x400000, 4), (0x800000, 4), (0x1000000, 4),
        };
        // The 7160 client replaces a bucket when it appears again in a later run. Error and Devoted share one
        // bucket, and Combat and PK share another. Splitting them left fewer nodes than the recorded count and
        // crashed the client at +0x30A3F when it freed the options profile, during play or on exit.
        var chatFontOrder = BucketOrder(kinds.Select(kind => kind.Type).ToArray()).ToArray();
        words.Add(TableHeader(kinds.Length));
        foreach (var index in chatFontOrder) { words.Add(kinds[index].Type); words.Add(kinds[index].Colour); }
        words.Add(TableHeader(kinds.Length));
        foreach (var index in chatFontOrder) { words.Add(kinds[index].Type); words.Add(0); }
        // Each chat window's channel: 1 say, 2 the general channel, 3 the fellowship, 4 the allegiance.
        words.Add(TableHeader(4));
        foreach (var (window, type) in new (uint, uint)[] { (1, 0x10), (2, 0x80000), (3, 0x10000), (4, 0x20000) }) { words.Add(window); words.Add(type); }
        // Text that opens its window when it arrives: broadcasts, fellowship and allegiance.
        words.Add(TableHeader(3));
        foreach (var type in new uint[] { 0x100, 0x10000, 0x20000 }) { words.Add(type); words.Add(1); }
        return words.ToArray();
    }

    /// <summary>What is worn, as a hash of InventProfile: by location (an ARHash) or by the item's id (an LRHash).</summary>
    private static void InventoryMap(AC2Writer data, SavedItem[] worn, bool byLocation)
    {
        // Match TableHeader's bucket count. The LRHash uses the entire 64-bit item ID.
        var items = worn.OrderBy(i => (byLocation ? i.Equipped : i.Id) % TableBuckets).ToArray();
        var payload = new List<uint> { TableHeader(items.Length) };
        for (var i = 0; i < items.Length; i++) {
            if (byLocation) payload.Add(items[i].Equipped);
            else { payload.Add((uint)items[i].Id); payload.Add((uint)(items[i].Id >> 32)); }
            payload.Add((uint)(2 + i * 4));
        }
        var objects = new List<Heap> { Native(byLocation ? 0x11u : 0x40u, payload.ToArray()) };
        foreach (var item in items) {
            var root = (uint)objects.Count + 1;
            objects.Add(Object(0x1F9, Ref(root + 1), Int(item.Mask), Int(item.Equipped), Int(item.Implement), ((uint)item.Id, 0x82), ((uint)(item.Id >> 32), 0xCD)));
            // The look: its scale, no appearance modifiers (AC2RE's own server leaves them null for an item without any) and the VisualDesc.
            objects.Add(Object(0x1A2, Ref(root + 2), Ref(Null), Ref(root + 3)));
            objects.Add(Native(0x70, 0x3F800000, 0x3F800000, 0x3F800000));
            objects.Add(Native(0x71, 2, item.Visual));
        }
        Graph(data, objects.ToArray());
    }

    /// <summary>An item definition's icon by its entity (set when the world loads).</summary>
    internal static Func<uint, uint>? IconFor;

    /// <summary>An item's own VisualDesc where it has one (the armoury's swords and shields, 0.4.77: their metal's colour and glow).</summary>
    internal static Func<SavedItem, byte[]?>? ItemLook;

    /// <summary>The item's VisualDesc: its own look, else flags 2 and its visual.</summary>
    private static void WriteLook(AC2Writer data, SavedItem item)
    {
        if (ItemLook?.Invoke(item) is { } look) data.Write(look);
        else { data.Write(2u); data.Write(item.Visual); }
    }

    /// <summary>
    /// The item's icon: its own, else its definition's, kept on the item from then on. The icon is not saved, so an item read
    /// back from the save and sent before anything filled it in drew an hourglass in the pack (30 November, "restore all the
    /// item icon images").
    /// </summary>
    internal static uint IconOf(SavedItem item)
    {
        if (item.Icon == 0 && IconFor?.Invoke(item.Entity) is { } icon and not 0) item.Icon = icon;
        // Still the game's question mark (or nothing): a picture by what the item's name says it is (1.0.1, GameServer.NamedIcon).
        if ((item.Icon == 0 || item.Icon == GameServer.QuestionMarkIcon) && IconByName?.Invoke(item.Name) is { } named and not 0) item.Icon = named;
        return item.Icon;
    }

    /// <summary>A picture by a word of an item's name, or 0 (set when the item icons are lent, GameServer.ActivateItemIcons).</summary>
    internal static Func<string, uint>? IconByName;

    internal static RawMessage Item(SavedCharacter owner, SavedItem item) => new(Op.CreateObject, OrderingType.UNORDERED, Build(data =>
    {
        IconOf(item);
        // Only a held item is parented to its holding location on the body; worn clothing has no object of its own in the
        // world (it shows on the body, Appearance.VisualDesc) and would otherwise be drawn in the hand its location word names.
        var held = Apparel.IsHand(item.Equipped);
        data.Write(item.Id); WriteLook(data, item);
        data.Write(held ? 0xA2u : 0u); data.Write(item.InstanceFor(owner)); data.Write((ushort)0);
        if (held) {
            data.Write(0x40000001u); data.Write(1u); data.Write(0x4000000Au); data.Write(1f); data.Write(0f);
            data.Write(owner.Id); data.Write(item.HeldAt = HoldingLocation(owner, item));
            data.Write(owner.Instance); data.Write((ushort)0);
        }
        else item.HeldAt = 0;
        data.Write(0UL);
        // The weenie description's fields come in the order of its flags: entity, name, icon (0x10), container (0x20) or
        // wielder (0x40), quantity (0x800). The icon is what the pack draws; without it the slot shows an hourglass.
        // AC2RE's world sends the item's base weenie as well (bitfield, value, PK flags, physics/movement/placement types) after its package
        // and entity; the 2002 game needed none of it. In AC2RE's order: package, entity, bitfield, name, icon, container or wielder,
        // quantity, value, PK flags, then the physics types.
        var package = ItemPackages.Of(item.Entity);
        var baseWeenie = ItemPackages.BaseWeenie(item.Entity);
        var mask = 0x02000804u | (item.Equipped != 0 ? 0x40u : 0x20u) | (item.Icon != 0 ? 0x10u : 0u) | (package != 0 ? 1u : 0u);
        if (baseWeenie is not null)
        {
            if (baseWeenie.bitfield != 0) mask |= 0x2;
            if (baseWeenie.value != 0) mask |= 0x1000;
            if (baseWeenie.pkAlwaysTruePermissions != 0) mask |= 0x200000;
            if (baseWeenie.pkAlwaysFalsePermissions != 0) mask |= 0x400000;
            if (baseWeenie.physicsTypeLow != 0) mask |= 0x8000;
            if (baseWeenie.physicsTypeHigh != 0) mask |= 0x10000;
            if (baseWeenie.movementEtherealLow != 0) mask |= 0x20000;
            if (baseWeenie.movementEtherealHigh != 0) mask |= 0x40000;
            if (baseWeenie.placementEtherealLow != 0) mask |= 0x80000;
            if (baseWeenie.placementEtherealHigh != 0) mask |= 0x100000;
            // The mask's own state bits (open 0x400, dead 0x4000, selectable 0x800000, no draw 0x1000000) as the base record has them.
            mask |= (uint)baseWeenie.packFlags & (0x400u | 0x4000u | 0x800000u | 0x1000000u);
        }
        data.Write(mask);
        if (package != 0) data.Write(package); // MyPackageID comes first, before the entity (AC2RE WeenieDesc)
        data.Write(item.Entity);
        if (baseWeenie is not null && baseWeenie.bitfield != 0) data.Write((uint)baseWeenie.bitfield);
        (item.NativeName ?? new StringInfo(item.Name)).write(data);
        if (item.Icon != 0) data.Write(item.Icon);
        data.Write(owner.Id); data.Write(item.Quantity);
        if (baseWeenie is not null)
        {
            if (baseWeenie.value != 0) data.Write(baseWeenie.value);
            if (baseWeenie.pkAlwaysTruePermissions != 0) data.Write(baseWeenie.pkAlwaysTruePermissions);
            if (baseWeenie.pkAlwaysFalsePermissions != 0) data.Write(baseWeenie.pkAlwaysFalsePermissions);
            if (baseWeenie.physicsTypeLow != 0) data.Write(baseWeenie.physicsTypeLow);
            if (baseWeenie.physicsTypeHigh != 0) data.Write(baseWeenie.physicsTypeHigh);
            if (baseWeenie.movementEtherealLow != 0) data.Write(baseWeenie.movementEtherealLow);
            if (baseWeenie.movementEtherealHigh != 0) data.Write(baseWeenie.movementEtherealHigh);
            if (baseWeenie.placementEtherealLow != 0) data.Write(baseWeenie.placementEtherealLow);
            if (baseWeenie.placementEtherealHigh != 0) data.Write(baseWeenie.placementEtherealHigh);
        }
    }));

    /// <summary>
    /// Where on the body a held item's model hangs (AC2RE HoldingLocation; the 2002 enum 0x2300005E: RHand 1, LHand 2, LHand2
    /// 0x11, RHand2 0x12). In the slot its definition prefers (IntStat 0x11A) an item hangs at its primary location (0x114), in
    /// the other hand at its secondary one (0x115). A sword's primary is the right hand and its secondary the left, so carried in
    /// the off hand it goes to the left; a bow's primary is the left hand. A shield's own slot is the off hand and its primary the
    /// left hand, its secondary the right: the off hand had always taken the secondary location, so a shield was drawn in the
    /// weapon's hand (0.4.66, your "they appear both with sword and shield on one hand").
    /// </summary>
    /// <remarks>
    /// The two hands never share a place (your "solve shield and weapons to be individual and not glued to each other"): a few
    /// weapons are left-handed like a bow (the Monouga Club and the Sclavus Axe: primary the left hand, preferred slot the main
    /// hand), and beside a shield they would take its place. The off hand's item keeps its own location (a shield stays on the
    /// left arm) and the main hand's takes its other one.
    /// </remarks>
    internal static uint HoldingLocation(SavedCharacter owner, SavedItem item)
    {
        var own = OwnHoldingLocation(item);
        if (item.Equipped == 0x40 && owner.Items.FirstOrDefault(other => other != item && other.Equipped == 0x80) is { } offHand &&
            OwnHoldingLocation(offHand) == own)
            foreach (var other in new[] { PrimaryHoldingLocation(item), item.Secondary, own == 1 ? 2u : 1u })
                if (other != 0 && other != own) return other;
        return own;
    }

    /// <summary>An item's location by its own definition alone: its primary one in its preferred slot, else its secondary one.</summary>
    private static uint OwnHoldingLocation(SavedItem item)
    {
        var preferred = item.Preferred is 0x40 or 0x80 ? item.Preferred : 0x40u;
        if (item.Equipped == preferred || item.Equipped is not (0x40 or 0x80)) return PrimaryHoldingLocation(item);
        return item.Secondary != 0 ? item.Secondary : item.Equipped == 0x80 ? 2u : 1u;
    }

    // The Fine Weapon loot template is a sword but names the Celestrum anchor as its primary hold.
    private static uint PrimaryHoldingLocation(SavedItem item) =>
        item.Implement == (uint)ImplementType.Sword && item.Hand == (uint)HeldAnchor.Celestrum
            ? (uint)HeldAnchor.RHand : item.Hand;

    /// <summary>
    /// Puts an item's model in its holder's hand (<c>Physics__Parent</c> 0x10087, AC2RE ParentMsg: the item with its lifetime
    /// stamp, the holder with its lifetime stamp and the item's next position stamp, the holding location, the orientation
    /// 0 Default). The retail server sends it with every equip (AC2RE WorldObject.setParent); only a world entry's
    /// CreateObject carries the parent otherwise, so a weapon equipped during a session stayed invisible (0.4.51).
    /// </summary>
    internal static RawMessage Parent(SavedCharacter owner, SavedItem item) => new(0x10087, OrderingType.UNORDERED, Build(data =>
    {
        data.Write(item.Id); data.Write(item.InstanceFor(owner)); data.Write((ushort)0);
        data.Write(owner.Id); data.Write(owner.Instance); data.Write(++item.PositionStamp);
        data.Write(item.HeldAt = HoldingLocation(owner, item)); data.Write(0u);
    }));

    /// <summary>
    /// Takes an item's model out of its holder's hand (<c>Physics__DeParent</c> 0x100C3, AC2RE DeParentMsg: the holder with
    /// its lifetime stamp, then the item with its lifetime stamp and its next position stamp), as the retail server does with
    /// every unequip.
    /// </summary>
    internal static RawMessage DeParent(SavedCharacter owner, SavedItem item) => new(0x100C3, OrderingType.UNORDERED, Build(data =>
    {
        data.Write(owner.Id); data.Write(owner.Instance); data.Write((ushort)0);
        data.Write(item.Id); data.Write(item.InstanceFor(owner)); data.Write(++item.PositionStamp);
        item.HeldAt = 0;
    }));

    internal static RawMessage CorpseItem(WorldActor corpse, SavedItem item) => new(Op.CreateObject, OrderingType.UNORDERED, Build(data =>
    {
        IconOf(item);
        data.Write(item.Id); WriteLook(data, item);
        data.Write(0u); data.Write((ushort)1); data.Write((ushort)0); data.Write(0UL);
        data.Write(0x02000824u | (item.Icon != 0 ? 0x10u : 0u)); data.Write(item.Entity); (item.NativeName ?? new StringInfo(item.Name)).write(data);
        if (item.Icon != 0) data.Write(item.Icon);
        data.Write(corpse.Id); data.Write(item.Quantity);
    }));

    /// <summary>An item as one another object holds (a trade partner's offer, TradeGameplay.cs): the corpse item's layout with the
    /// holder as its container.</summary>
    internal static RawMessage HeldBy(ulong holder, SavedItem item) => new(Op.CreateObject, OrderingType.UNORDERED, Build(data =>
    {
        IconOf(item);
        data.Write(item.Id); WriteLook(data, item);
        data.Write(0u); data.Write((ushort)1); data.Write((ushort)0); data.Write(0UL);
        data.Write(0x02000824u | (item.Icon != 0 ? 0x10u : 0u)); data.Write(item.Entity); (item.NativeName ?? new StringInfo(item.Name)).write(data);
        if (item.Icon != 0) data.Write(item.Icon);
        data.Write(holder); data.Write(item.Quantity);
    }));

    internal static RawMessage OpenedLoot(ulong container, IEnumerable<ulong> ids) => Call(0x820E005D, Build(data =>
    {
        Integer(data, 0);
        LootList(data, []);
        LootList(data, ids);
        Identity(data, container);
    }));

    internal static RawMessage ClosedLoot(ulong container) => Call(0x820E0060, Build(data =>
    {
        Integer(data, 0); Identity(data, container);
    }));

    /// <summary>The 2002 MoveItem_Done (CInventorySystem fn 2). InvMoveDesc's own dump function names these fields;
    /// the client removes word 35 from its source list and adds word 23 at actualTargetSlot (word 19).</summary>
    internal static RawMessage LootMoved(LootRequest request, SavedItem? owned = null, uint packSlot = 0, uint error = 0)
    {
        var bytes = (byte[])(request.MoveData ?? throw new InvalidOperationException("No 2002 move descriptor.")).Clone();
        if (IsLegionsMove(bytes)) return LegionsLootMoved(bytes, request, owned, packSlot, error);
        void Set(int word, uint value, byte tag = 2)
        { BitConverter.GetBytes(value).CopyTo(bytes, 28 + word * 4); bytes[196 + word] = tag; }
        Set(33, error);
        if (owned is not null)
        {
            Set(1, request.SourceSlot, 4);
            Set(6, 1); // checked by the server
            Set(17, owned.Entity);
            Set(18, 1); // the whole original item leaves the corpse
            Set(19, packSlot, 4);
            Set(20, 0); Set(21, 1, 4);
            Set(23, (uint)owned.Id, 0x84); Set(24, (uint)(owned.Id >> 32), 0xCD);
            Set(25, 1); // complete without waiting for a pickup animation
            Set(31, owned.Visual);
        }
        return Call(0x820E005E, bytes);
    }

    /// <summary>Whether a move descriptor is the Legions client's: AC2RE's InvMoveDesc, 51 words (PackRequest reads the same).</summary>
    internal static bool IsLegionsMove(byte[] bytes) =>
        bytes.Length == 284 && BitConverter.ToUInt32(bytes, 20) == 0x01F80000 && BitConverter.ToUInt32(bytes, 24) == 51;

    /// <summary>
    /// The Legions MoveItem_Done (0x820E005E) of an item taken into the pack from a corpse, a shop window or a bench. The 7160 library's
    /// MoveItem_Done script (0x000E6810 in 0x56000005) reads the error (word 40); with allItemUnitsTaken (23) it takes the item out of
    /// the list it came from; then, only when splitItemId (28-29) is not 0, puts that id in the target's list at actualTargetSlot (24)
    /// and draws it there. The pack's copy has an id of its own, so it goes in splitItemId. Until engine 1.0.9.234 the reply was the
    /// 2002 one (42 words), read by the Legions game with the wrong words: a taken item never joined the pack's list (the pack showed
    /// it only after its next full reset, when an item was used), and the corpse's copy, destroyed 30 s later, left an hourglass in the
    /// pack ("does not have object 0x8191…", your elixirs at 12:24 on 10 December).
    /// </summary>
    private static RawMessage LegionsLootMoved(byte[] bytes, LootRequest request, SavedItem? owned, uint packSlot, uint error)
    {
        const int Words = 51;
        void Set(int word, uint value, byte tag = 2) { BitConverter.GetBytes(value).CopyTo(bytes, 28 + word * 4); bytes[28 + Words * 4 + word] = tag; }
        void Id(int word, ulong id) { Set(word, (uint)id, 0x84); Set(word + 1, (uint)(id >> 32), 0xCD); }
        Set(40, error);
        if (owned is not null)
        {
            Set(1, request.SourceSlot, 4); Set(39, request.SourceSlot, 4); // actualFromSlot, fromSlot
            Set(7, 1); // noCheck: the server checked it
            Id(8, request.Player); // actualTargetContainerId
            Set(22, owned.Entity); Set(23, 1); // splitItemEntityDid; allItemUnitsTaken: the whole item leaves its container
            Set(24, packSlot, 4); // actualTargetSlot
            Set(26, owned.Quantity, 4); // quantity
            Id(28, owned.Id); // splitItemId: the pack's own copy
            Set(31, 1); // noAnim: no pickup animation to wait for
            Id(36, request.Container); // actualFromContainerId
            Set(38, owned.Visual); // itemVisualDescDid
            Set(47, 1); // doContain
        }
        return Call(0x820E005E, bytes);
    }

    /// <summary>
    /// The Legions whole-item move descriptor for a double-clicked corpse, shop or bench item (51 words, AC2RE's InvMoveDesc order, with the
    /// tags the 7160 game itself writes: ints 2, slots and counts 4, ids 0x84/0xCD, a null id 0x82/0xCD, a null reference 1).
    /// </summary>
    internal static byte[] LegionsPickup(ulong player, ulong corpse, ulong item, uint source, uint target)
    {
        var f = Enumerable.Repeat(Int(0), 51).ToArray();
        void Id(int at, ulong id) { f[at] = ((uint)id, id == 0 ? (byte)0x82 : (byte)0x84); f[at + 1] = ((uint)(id >> 32), 0xCD); }
        f[1] = (source, 4); Id(2, player); Id(8, player); f[10] = Int(1); f[11] = (target, 4); f[13] = Int(1);
        Id(16, corpse); Id(18, 0); f[23] = Int(1); f[24] = (target, 4); f[25] = (1, 4); f[26] = (1, 4);
        Id(28, item); f[30] = (uint.MaxValue, 1); Id(32, player); Id(36, corpse); f[39] = (source, 4);
        Id(44, item); f[47] = Int(1); f[50] = (target, 4);
        return Build(data => Graph(data, Object(0x1F8, f)));
    }

    /// <summary>Build the 2002 whole-item move descriptor for a corpse item's use request (the Legions one for a Legions game).</summary>
    internal static byte[] CorpsePickup(ulong player, ulong corpse, ulong item, uint source, uint target, bool legions = false)
    {
        if (legions) return LegionsPickup(player, corpse, item, source, target);
        var f = Enumerable.Repeat(Int(0), 42).ToArray();
        void Id(int at, ulong id) { f[at] = ((uint)id, 0x84); f[at + 1] = ((uint)(id >> 32), 0xCD); }
        foreach (var at in new[] { 2, 7, 26 }) Id(at, player);
        foreach (var at in new[] { 13, 29 }) Id(at, corpse);
        foreach (var at in new[] { 23, 35 }) Id(at, item);
        f[0] = Int(1); f[1] = (source, 4); f[32] = (source, 4);
        f[9] = (target, 4); f[19] = (target, 4); f[41] = (target, 4);
        f[10] = Int(0x24); f[11] = Int(1); f[12] = (0x1F, 4);
        f[18] = Int(1); f[20] = (1, 4); f[21] = (1, 4);
        f[28] = Int(1); f[38] = Int(1); f[40] = Int(1);
        return Build(data => Graph(data, Object(0x1F8, f)));
    }

    internal static RawMessage SaleResult(ulong owner, uint ordinal) => Call(0x820F0009, Build(data =>
    {
        Identity(data, owner); Integer(data, ordinal); Identity(data, 0);
    }));

    internal static RawMessage ItemRemoved(ulong item) => Call(0x820E0058, Build(data => Identity(data, item)));

    /// <summary>
    /// The game's equip (0x820E0051) or unequip (0x820E0056) acknowledgement in the layout of the real 2002 client's own
    /// equip request (recorded in server.log): the 18-word InvEquipDesc (the item, the slot, the owner twice, the state
    /// word, the error word 0, the slots taken, the actual slot and, for an item that goes back to the pack, its pack
    /// position) and the 6-word EquipItemProfile. Field meanings and the state words (0xCE main hand, 0x8E off hand, 0x9E
    /// unworn) come from Pyrealium's retail captures and AC2RE's InvEquipDesc; the 2002 layout is that one without the
    /// "precluded slots" word. The profile is sent as the client itself sends it, all zero: which of the later client's
    /// seven profile words the 2002 client lacks is not recorded anywhere, and a misplaced hand location would be worse
    /// than none. Without this acknowledgement the game does not finish the equip or draw the slot.
    /// The Legions client's (7160) descriptor has 19 words and its profile 7, AC2RE's layout (<see cref="EquipmentRequest"/>); the
    /// acknowledgement is written in the layout the player's game sent its own requests in.
    /// </summary>
    /// <param name="words">The descriptor's word count: 19 (Legions) or 18 (the 2002 game).</param>
    /// <param name="bagPosition">For an unequip, where the item goes in the pack.</param>
    /// <param name="leavesPackAt">For an equip, where the item is in the game's pack list when this arrives (word 17, the
    /// game's own request carries it there too). The 2002 game's EquipItem_Done (CInventorySystem fn 0xC) takes the item out
    /// of its pack list itself and refuses the equip ("Client and server contents lists out of synch", error 1050) when the
    /// position it found the item at is not this word. Null leaves the word 0, as equip styles A-C always sent it.</param>
    internal static RawMessage HandEquipment(ulong owner, SavedItem item, uint slot, uint otherHands, bool equipped, uint bagPosition,
        uint? leavesPackAt = null, int words = EquipmentRequest.LegionsWords)
    {
        // Legions' descriptor (AC2RE's) has a "precluded slots" word, left 0, before the target pack position; the words that
        // follow are the 2002 descriptor's, one place on (the comments here number the 2002 words).
        var s = EquipmentRequest.Shift(words);
        var f = Enumerable.Repeat(Int(0), words).ToArray();
        f[1] = Ref(2); f[2] = Int(1);
        f[3] = ((uint)item.Id, 0x84); f[4] = ((uint)(item.Id >> 32), 0xCD);
        f[6 + s] = (slot, 4);
        foreach (var at in new[] { 7 + s, 9 + s }) { f[at] = ((uint)owner, 0x84); f[at + 1] = ((uint)(owner >> 32), 0xCD); }
        f[11 + s] = Int(equipped ? (slot == 0x40 ? 0xCEu : slot == 0x80 ? 0x8Eu : 0xEu) : 0x9Eu);
        f[13 + s] = Int(slot | otherHands); f[14 + s] = (slot, 4);
        f[15 + s] = (0, 0x82); f[16 + s] = (0, 0xCD);
        if (!equipped)
        {
            // UnEquipItem_Done (fn 0x14) inserts the item into the pack list at word 17 (copied into the move's
            // destination by InvMoveDesc fn 0x5); word 5 is where the game's own unequip request names it.
            f[5 + s] = f[17 + s] = (bagPosition, bagPosition != 0 ? (byte)4 : (byte)2);
        }
        else if (leavesPackAt is { } position) f[17 + s] = (position, 4);
        var profile = Enumerable.Repeat(Int(0), EquipmentRequest.ProfileWords(words)).ToArray();
        var ack = Call(equipped ? 0x820E0051u : 0x820E0056u, Build(data => Graph(data, Object(0x1F6, f), Object(0x1F5, profile))));
        if (Experiment.Has("eqlog")) Log.Info($"EQLOG ack 0x{(equipped ? 0x820E0051u : 0x820E0056u):X8}: {Convert.ToHexString(ack.Body)}");
        return ack;
    }

    /// <summary>
    /// The usage reply (<c>WM_Usage</c> 0x21, the call portals and NPCs are answered with) for an item used from the pack or
    /// the paperdoll. The 2002 game marks an item it sends a use request for as busy, an hourglass over its icon
    /// (CUsageSystem fn 0x4, state 0x40000005); only this reply's handler (CPlayer fn 0x7D, CUsageSystem fn 0xA) sets it
    /// back to normal, for the item in UsageDesc words 2-3 and any target in words 9-10. The descriptor is the one the game
    /// sends with its own request: the 20 words and their tags, and the StringInfo word 0 refers to. Word 11 is the error (0)
    /// and word 17 the flags: the game's 0x13C plus 0x80, which UsageDesc fn 0x1B reads as "no message", since the server
    /// says in chat what the use did.
    /// </summary>
    internal static RawMessage ItemUsed(ulong user, ulong item, ulong target = 0)
    {
        var f = Enumerable.Repeat(Int(0), 20).ToArray();
        f[0] = Ref(2); f[1] = Ref(Null);
        f[2] = ((uint)item, 0x84); f[3] = ((uint)(item >> 32), 0xCD);
        f[4] = Ref(Null);
        f[6] = ((uint)user, 0x84); f[7] = ((uint)(user >> 32), 0xCD);
        f[8] = (0xBF800000, 3);
        f[9] = ((uint)target, 0x82); f[10] = ((uint)(target >> 32), 0xCD);
        f[12] = (0, 0x82); f[13] = (0, 0xCD);
        f[15] = Ref(Null);
        f[17] = Int(0x13C | 0x80);
        return Call(0x82160021, Build(data => Graph(data, Object(0x245, f), Native(0x6A, 0x4E1AEC40, 0x25000014, 0))));
    }

    /// <summary>The death notice the game shows (<c>WM_Death</c> 0x2B): a literal reason.</summary>
    internal static RawMessage DeathNotice(string reason) => Call(0x8207002B, Build(data => Text(data, reason)));

    /// <summary>The death flag (<c>WM_Death</c> 0x33): locks the player's interface while dead, which is also what offers Resurrect, and unlocks it again.</summary>
    internal static RawMessage LockPlayer(bool dead) => Call(0x82070033, Build(data => Integer(data, dead ? 1u : 0u)));

    /// <summary>
    /// Freezes or frees the player's own movement (<c>WM_Player</c> 0x21, AC2RE SetMovementFrozenCEvt: one flag). The 2002 game has
    /// it (WM_Player fn 0x21 calls CPlayer fn 0x81, which sets gmEntity fn 0x78) and nothing in its own scripts calls it, so only the
    /// server freezes or frees. The retail server frees the player at the end of every resurrection; 0.4.51 does the same, so a
    /// resurrected player can always move again (your "let the player move after resurrection").
    /// </summary>
    internal static RawMessage MovementFrozen(bool frozen) => Call(0x82120021, Build(data => Integer(data, frozen ? 1u : 0u)));

    /// <summary>
    /// One of the loot window's id lists: a one-object graph of the native id list 0x3B, the same list Initialize sends
    /// for the backpack: [5][1][1][0x44000100][0][0xFFFF003B][count][count ids][0]. The closing 0 is the field count
    /// <see cref="Graph"/> writes after every native payload; until 0.4.16 this list carried a second one, which the game
    /// read as the start of the next argument, so it could not unpack the reply and never opened the window.
    /// </summary>
    private static void LootList(AC2Writer data, IEnumerable<ulong> itemIds)
    {
        var ids = itemIds.Take(33).ToArray();
        if (ids.Length > 32) throw new InvalidDataException("A corpse cannot display more than 32 items.");
        var values = new List<uint> { (uint)ids.Length };
        foreach (var id in ids) { values.Add((uint)id); values.Add((uint)(id >> 32)); }
        Graph(data, Native(0x3B, values.ToArray()));
    }

    internal static RawMessage Selection(ulong id, uint health, uint maximum, uint vigor = 0, uint maxVigor = 0) =>
        Call(0x8212002C, Build(data =>
        {
            Graph(data, Native(0xAB, 0x40000001, health, 0, maximum, vigor, 0, maxVigor));
            Identity(data, id);
        }));

    internal static void SendVitals(Connection client, SavedCharacter character)
    {
        foreach (var (key, value) in new (uint, uint)[] {
            (0x100, character.RawHealth), (0x101, character.RawVigor),
            (0x102, character.Health), (0x103, character.Vigor),
            (0x107, character.HealthCap), (0x108, character.VigorCap), (0x12E, character.Level), (0xC1C, character.Gold) })
            client.Send(new RawMessage(0x10069, OrderingType.PRIVATE_ORDERED,
                Build(data => { data.Write(key); data.Write(value); })));
    }

    /// <summary>
    /// Total and available experience (stats 300 and 301): as 64-bit numbers (0x100D4), which the experience bar reads, and as
    /// the 32-bit numbers the 2002 game also has under the same keys (later clients call them "OBSOLETE_TotalXP/AvailableXP";
    /// the 2002 skills window asks its own script for the experience it may spend), capped at the largest 32-bit number.
    /// </summary>
    internal static void SendExperience(Connection client, SavedCharacter character)
    {
        foreach (var (key, value) in new (uint, ulong)[] {
            (0x12C, character.Experience), (0x12D, character.AvailableExperience) })
        {
            client.Send(new RawMessage(0x100D4, OrderingType.PRIVATE_ORDERED,
                Build(data => { data.Write(key); data.Write(value); })));
            client.Send(new RawMessage(0x10069, OrderingType.PRIVATE_ORDERED,
                Build(data => { data.Write(key); data.Write((uint)Math.Min(value, uint.MaxValue)); })));
        }
    }

    /// <summary>
    /// Total and available craft experience (64-bit stats 1000 and 1001, the script library's Player::GetTotalCraftExperience and
    /// GetAvailableCraftExperience): the Craft tab's free pool, which its raise spends (NativeCraft.cs).
    /// </summary>
    internal static void SendCraftExperience(Connection client, SavedCharacter character)
    {
        foreach (var (key, value) in new (uint, ulong)[] { (1000, character.TotalCraftExperience), (1001, character.AvailableCraftExperience) })
            client.Send(new RawMessage(0x100D4, OrderingType.PRIVATE_ORDERED, Build(data => { data.Write(key); data.Write(value); })));
    }
}
