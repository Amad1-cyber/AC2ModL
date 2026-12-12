// SPDX-License-Identifier: AGPL-3.0-only
// Placement metadata and basic native object framing follow Pyrealium.
using System.Globalization;
using System.Text.Json;
using AC2RE.Definitions;
using StringInfo = AC2RE.Definitions.StringInfo;

namespace MODAC2.Server;

internal sealed class WorldActor
{
    internal WorldActor CraftCopy()
    {
        var copy = (WorldActor)MemberwiseClone();
        copy.Orientation = (float[])Orientation.Clone(); copy.Effects = new(); copy.DamageBy = new();
        copy.Topics = new(Topics); copy.StoreOffers = new(StoreOffers); return copy;
    }
    public ulong Id;
    public uint Entity, Visual, Type;
    public Placement At = null!;
    public Placement SpawnAt = null!;
    public float[] Orientation = [1, 0, 0, 0];
    public float Scale = 1;
    public string Name = "";
    public StringInfo? NativeName;
    public uint Maximum = 100, Health = 100, Damage = 5, Level = 1, Xp = 10;

    /// <summary>
    /// How far (metres) the creature notices a player, and how far from its spawn point it will chase one (0: no limit beyond
    /// the general one). Both come from the recovered creature profile.
    /// </summary>
    public float Perception, Homesick, NextAggroCheck;
    public bool IsCreature => (Type & 0xFFFF0000) == 0x10000 && (Type & 0xFFFF) == 0x4F;
    public bool IsNpc => (Type & 0xFFFF) == 0x4F && !IsCreature;
    public bool IsPortal => Type == 0x70081;
    public bool IsLifestone => Type == 0x50081;
    public float RespawnAt, NextAttack;
    /// <summary>Seconds before it returns once defeated, set in World Craft; 0 keeps the rule (30 s, a warden 10 minutes).</summary>
    public float RespawnSeconds;
    /// <summary>The side a creature turned to round an obstacle (1 left, -1 right, 0 none), kept while it is still blocked.</summary>
    public int DetourSide;
    /// <summary>
    /// Made by Kingsland to fill the land, the dungeons and the vaults (WorldPopulation.Populace.cs), not recorded by the
    /// captures: content that follows where a kind of creature lives (the retail quests' givers) looks at the recorded ones.
    /// </summary>
    public bool Generated;
    /// <summary>How a creature's chase indoors is getting on (CreaturePath.Progress).</summary>
    public CreaturePath.Progress Chase = new();
    /// <summary>Effects of players' skills at work on the creature (damage over time), and until when it is stunned.</summary>
    public List<ActiveEffect> Effects = new();
    public float StunnedUntil;
    /// <summary>The body parts hard blows have cut off it since it last came back (BodyPartsGameplay.cs).</summary>
    public List<string> Severed = new();
    /// <summary>
    /// Kingsland's creature behaviour (CreatureAggression): until when it flees (0: it is not fleeing), whether it has fled this
    /// life, since when it has lost sight of its prey (0: in sight), where it last saw them, and (after a retreat) from when it
    /// may recover its health at home.
    /// </summary>
    public float FleeUntil, LostSince, RecoverAt;
    public bool Fled;
    public Placement? LastSeenAt;
    public ulong Attacker;
    /// <summary>Damage done to it this life, by player (the kill goes to the most: GameServer.KillCredit).</summary>
    public Dictionary<ulong, uint> DamageBy = new();
    public ushort Instance = 1;
    public ushort VisualStamp;
    /// <summary>The stamp of the object's last position sent (BroadcastCreaturePosition); a new instance starts again from 0.</summary>
    public ushort PositionStamp;
    public uint Mode = 0x40000001;
    public Placement? Destination;
    /// <summary>A dungeon's exit portal: one place per portal hall; the traveller goes to the hall nearest their own town.</summary>
    public List<(string Hall, Placement At)>? HallExits;
    public uint RequiredLevel = 1;
    public uint StoreTemplate;
    /// <summary>The Legions data's store group the vendor keeps (stat 314, StoreGroup) and its name there ("Mined Traits").</summary>
    public uint StoreGroup;
    public string StoreTitle = "";
    /// <summary>The object's own text from the installed data (stat 258, Description): a teaching stone's lesson.</summary>
    public string Description = "";
    /// <summary>Made by a world event (a raider or a roaming boss): it does not come back after it dies or the event ends.</summary>
    public bool Temporary;
    /// <summary>The dungeon this creature is the warden (boss) of, or null (see DungeonBossGameplay.cs).</summary>
    public string? WardenOf;
    /// <summary>A portal into a dungeon the 2002 game cannot draw: what it says instead of taking anyone in (content/dungeons.json "sealed"), else null.</summary>
    public string? Sealed;
    /// <summary>The vault glyph this creature hoards and may drop; the glyph a vault's entrance opens for (VaultGlyphs.cs).</summary>
    public string? Glyph, RequiredGlyph;
    public List<string> Topics = new();
    public List<StoreOffer> StoreOffers = new();
    public bool CraftMerchant;
    public bool CraftPerson, CraftSign;
    public SavedItem? CraftGroundItem;
    public uint[]? CraftLoot;
    // Original content identity stays on the server when a later NPC needs a compatible 2002 entity on the wire.
    public uint NpcSourceEntity;
    public string NpcOrigin = "", NpcRole = "";
    public bool RebuiltNpc;
    public byte[]? NpcVisual;

    private static readonly Lazy<byte[]?> HumanBody = new(() =>
    {
        try { return Appearance.VisualDesc(new SavedCharacter { Species = SpeciesType.Human, Sex = SexType.Male }); }
        catch (Exception e) { Log.Warn($"humcreature: no human body ({e.Message})"); return null; }
    });

    public RawMessage Create(byte[]? targetGlow = null) => new(Op.CreateObject, OrderingType.UNORDERED, Script2002.Build(data =>
    {
        data.Write(Id);
        // EXPERIMENT (humcreature): every creature drawn with a human body, to see whether the game draws a creature sent the way it draws an NPC.
        var body = NpcVisual ?? (IsCreature && Experiment.Has("humcreature") ? HumanBody.Value : null);
        if (body is not null) data.Write(body);
        else if (IsCreature && targetGlow is not null && !Experiment.Has("vdb")) TargetGlow.WriteVisual(data, Visual, targetGlow);
        else if (IsCreature && Experiment.Has("vdb")) { data.Write(1u); data.Write(Visual); }   // EXPERIMENT: the creature's visual as a database entry
        else { data.Write(2u); data.Write(Visual); }
        // EXPERIMENT (cmode0): a creature without a starting mode (physics flags without MODE), in case its motion tables lack "peace".
        var noMode = IsCreature && Experiment.Has("cmode0");
        data.Write(noMode ? 0x8000u : 0x8080u); data.Write(Instance); data.Write(VisualStamp); if (!noMode) data.Write(Mode);
        data.Write(At.Cell); data.Write(At.X); data.Write(At.Y); data.Write(At.Z + (IsCreature && Experiment.Has("cup") ? 3f : 0f)); // EXPERIMENT (cup): creatures 3 m higher, in case they stand below the ground
        foreach (var value in Orientation) data.Write(value);
        data.Write(0UL);
        // MODAC2_EXP=cpkg sends a creature as AC2RE's world does (WeenieDesc: its script class first, then the entity, bitfield, name and scale, then the base
        // weenie's value, PK flags and physics, movement and placement types). Tried 9 December 2026: the Legions game still drew no model for it.
        var package = IsCreature && Experiment.Has("cpkg") ? ItemPackages.Of(Entity) : 0u; // EXPERIMENT (cpkg): off by default, it did not make the creatures draw
        var baseWeenie = package != 0 && !Experiment.Has("pkgonly") ? ItemPackages.BaseWeenie(Entity) : null;
        var mask = 0x02000086u | (package != 0 ? 1u : 0u);
        if (baseWeenie is not null)
        {
            if (baseWeenie.value != 0) mask |= 0x1000;
            if (baseWeenie.pkAlwaysTruePermissions != 0) mask |= 0x200000;
            if (baseWeenie.pkAlwaysFalsePermissions != 0) mask |= 0x400000;
            if (baseWeenie.physicsTypeLow != 0) mask |= 0x8000;
            if (baseWeenie.physicsTypeHigh != 0) mask |= 0x10000;
            if (baseWeenie.movementEtherealLow != 0) mask |= 0x20000;
            if (baseWeenie.movementEtherealHigh != 0) mask |= 0x40000;
            if (baseWeenie.placementEtherealLow != 0) mask |= 0x80000;
            if (baseWeenie.placementEtherealHigh != 0) mask |= 0x100000;
        }
        data.Write(mask);
        if (package != 0) data.Write(package);
        data.Write(IsCreature && Experiment.Has("cent") ? NpcPopulation.CompatibleEntity : Entity); data.Write(2u); // EXPERIMENT (cent): a creature under an NPC-compatible entity
        (NativeName ?? new StringInfo(Name)).write(data);
        data.Write(Scale);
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
}

internal sealed partial class WorldPopulation
{
    public byte[]? TargetGlowEffect { get; private set; }
    public Dictionary<ulong, WorldActor> Actors { get; } = new();
    /// <summary>The map's own notes as the data has them: name and the note's two position words (TeleportGameplay places them).</summary>
    public List<(string Name, uint X, uint Y)> MapNoteRows { get; } = new();
    /// <summary>The data's own shard and crystal objects: entity, name, model, and the words they hold (stat 258).</summary>
    public List<(uint Entity, string Name, uint Visual, string Words)> ShardDefinitions { get; } = new();
    /// <summary>The vaults' shards where the captures saw them in the retail game ("Arwic Shard" in 0x00BD0100, the Arwic Vault's
    /// inner chamber): VaultShards stands each vault's there when a portal leads into that chamber.</summary>
    public List<WorldActor> CapturedShards { get; } = new();
    /// <summary>The wilderness camps' spots (WorldPopulation.Populace.cs), where Kingsland's mining stones stand beside them (MiningGameplay.cs).</summary>
    public List<Placement> CampSpots { get; } = new();
    /// <summary>Every mining stone in the world (MiningGameplay.cs), and each mine kind's own 2002 model.</summary>
    public HashSet<ulong> Mines { get; } = new();
    public Dictionary<uint, uint> MineLooks { get; } = new();
    public Dictionary<uint, SkillDefinition> Skills { get; } = new();
    /// <summary>The effects the skills name that this server applies (heals, damage, over time, stuns), by record.</summary>
    public Dictionary<uint, SkillEffect> Effects { get; } = new();
    public Dictionary<uint, EmoteDefinition> Emotes { get; private set; } = new();
    /// <summary>The rooms of the dungeons that have something placed in them (see <see cref="DungeonCells"/>).</summary>
    public DungeonCells Dungeons { get; private set; } = new();
    public Dictionary<uint, SkillAdvancement> SkillAdvancement { get; } = new();
    public AnimationCatalog Animations { get; private set; } = null!;
    public SurfacePlacement Surfaces { get; private set; } = null!;
    public int SurfaceAdjusted { get; private set; }
    public List<ulong> SurfaceUnresolved { get; } = new();
    /// <summary>Placements brought down from a roof, rock or treetop to the ground (SurfacePlacement.PlaceCaptured): id, name, metres, cell.</summary>
    public List<(ulong Id, string Name, float Metres, uint Cell)> SurfaceLowered { get; } = new();
    public List<HuntQuest> HuntQuests { get; } = new();
    /// <summary>Every dungeon with its portals (see <see cref="DungeonPortals"/>).</summary>
    public List<DungeonPortals.Dungeon> DungeonList { get; private set; } = new();
    /// <summary>The vaults' glyphs (see <see cref="VaultGlyphs"/>).</summary>
    public VaultGlyphs Glyphs { get; private set; } = new();
    /// <summary>
    /// What a quest item without an installed item of its own is made on (a collect quest's Cutter Beetle Mandible): the glyphs'
    /// Runic Talisman, or, where the 2002 reading of the talisman fails (the Legions data, whose vaults open without glyphs), the same
    /// talisman read by <see cref="OwnVisual"/>. Before build 235 the Legions world had none, so no collect quest's item ever dropped
    /// (your "the cutter beetles dont drop mandibles").
    /// </summary>
    public SavedItem? QuestToken { get; private set; }

    private static SavedItem? QuestTokenOf(DatReader portal)
    {
        var qualities = new DataId(0x81000000 | (VaultGlyphs.GlyphEntity & 0xFFFFFF));
        if (!portal.contains(new DataId(VaultGlyphs.GlyphEntity)) || !portal.contains(qualities)) return null;
        try
        {
            using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(qualities)));
            var quality = new CBaseQualities(reader);
            var visual = OwnVisual(portal, quality);
            var icon = quality.weenieDesc?.iconDid.id ?? 0;
            if (visual == 0 || icon == 0 || !portal.contains(new DataId(icon))) return null;
            return new SavedItem { Entity = VaultGlyphs.GlyphEntity, Visual = visual, Icon = icon, Mask = 0, Hand = 1, Name = "Quest item" };
        }
        catch (Exception) { return null; }
    }
    /// <summary>The game's own Story scenes, from the installed acts (StoryScenes.cs).</summary>
    public StoryScenes Scenes { get; private set; } = new();
    /// <summary>The vaults' story shards, each at the far end of the place its glyph opens (VaultShards.cs).</summary>
    public VaultShards Shards { get; private set; } = new();
    /// <summary>The live world's content updates (see <see cref="LiveWorld"/>).</summary>
    public LiveWorld Live { get; private set; } = LiveWorld.Empty;
    /// <summary>Hunts whose giver is placed but whose creatures the 2002 world does not have.</summary>
    public List<HuntQuest> HuntsWithoutTargets { get; } = new();

    /// <summary>An NPC's own identity: the original entity of a reconstructed NPC, else the entity it is.</summary>
    public static uint NpcIdentity(WorldActor npc) => npc.NpcSourceEntity != 0 ? npc.NpcSourceEntity : npc.Entity;
    public Dictionary<uint, List<ObservedLootBundle>> LootBundles { get; } = new();
    /// <summary>A creature kind without an observed table → the kind whose table it drops from (Kingsland's rule: kin, else level).</summary>
    public Dictionary<uint, uint> LootKin { get; } = new();
    public int LootByKinKinds { get; private set; }
    /// <summary>Words that say nothing about a creature's kind ("Brave Crawlspace Vermin" is a Vermin, not a "Brave").</summary>
    private static readonly HashSet<string> LootKinIgnored = new(StringComparer.OrdinalIgnoreCase)
        { "Brave", "Elder", "Young", "Old", "Great", "Greater", "Lesser", "Dread", "Dark", "Lost", "Wild", "Giant", "Small", "Large", "the", "of" };
    public HashSet<uint> TradeableItems { get; } = new();
    public Dictionary<uint, SavedItem> ItemTemplates { get; } = new();
    public CraftCatalog Crafting { get; private set; } = new();
    /// <summary>The 2002 treasure system's item properties (armour, damage, speed, vigor cost), read from the installed data.</summary>
    public RetailItemProperties ItemProperties { get; private set; } = new();
    /// <summary>Kingsland's treasure: every weapon, armour, shield and jewel the data can draw, in eight grades (0.4.34).</summary>
    public TreasureCatalog Treasure { get; private set; } = new();
    /// <summary>Asheron's Call 2's own quests as the installed data holds them: ids, names, journal lines (0.4.34).</summary>
    public List<RetailQuest> RetailQuests { get; private set; } = new();
    public NpcPopulation.Coverage NpcCoverage { get; private set; } = new(0, 0, 0, 0);
    public SavedItem? HealthPotion { get; private set; }
    public Dictionary<SpeciesType, List<SavedItem>> Weapons { get; } = new();
    private readonly Dictionary<uint, List<WorldActor>> _blocks = new();
    internal static uint Hex(string? value) => Convert.ToUInt32((value ?? "0").Replace("0x", ""), 16);
    private static ulong LongHex(string? value) => Convert.ToUInt64((value ?? "0").Replace("0x", ""), 16);
    private static string? S(JsonElement row, string key) => row.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : null;
    private static float F(JsonElement row, string key, float fallback = 0) => float.TryParse(S(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static uint U(JsonElement row, string key, uint fallback = 0) => uint.TryParse(S(row, key), out var value) ? value : fallback;

    public static WorldPopulation Load(string gameDirectory)
    {
        var population = new WorldPopulation();
        var path = Path.Combine(AppContext.BaseDirectory, "content", "world.json");
        if (!File.Exists(path)) { Log.Warn("No content/world.json found: world population is unavailable."); return population; }
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        using var portal = new DatReader(Path.Combine(gameDirectory, "portal.dat"));
        using var cells = new DatReader(Path.Combine(gameDirectory, "cell_1.dat"));
        using var language = new DatReader(Path.Combine(gameDirectory, "local_English.dat"));
        // MODAC2_TARGET_GLOW=off leaves the light out of every creature's description (the real-game check compares the two).
        if (Environment.GetEnvironmentVariable("MODAC2_TARGET_GLOW") is "off")
            Log.Info("Target glow: off (MODAC2_TARGET_GLOW=off).");
        else if (portal.contains(new DataId(TargetGlow.LightTable)))
            population.TargetGlowEffect = TargetGlow.Load(portal);
        else Log.Warn("The installed game has no target light effect; selected enemies will not be illuminated.");
        population.HealthPotion = LoadDevelopmentPotion(portal);
        var qualities = new Dictionary<uint, CBaseQualities?>();
        var names = new Dictionary<uint, StringTable?>();
        string Lookup(StringInfo info) => info.literalValue ?? LookupIn(info.tableDid.id, info.stringId, 0);
        // A table's entry either holds its text or names the table that does (its "table" word: the retail quests' names in
        // 0x250013xx point on to 0x250A1300 and the like), where the same string id is looked up in turn.
        string LookupIn(uint tableId, StringId stringId, int depth)
        {
            if (!names.TryGetValue(tableId, out var table))
            {
                table = null;
                var did = new DataId(tableId);
                if (language.contains(did))
                    try { using var reader = new AC2Reader(new MemoryStream(language.readFileBytes(did))); table = new StringTable(reader); }
                    catch (Exception) { /* Some localized tables use unsupported layouts. */ }
                names[tableId] = table;
            }
            var entry = table?.strings.GetValueOrDefault(stringId);
            if (entry is null) return "";
            if (entry.strings.FirstOrDefault() is { Length: > 0 } text) return text;
            return depth < 3 && entry.table != 0 && entry.table != tableId ? LookupIn(entry.table, stringId, depth + 1) : "";
        }
        // A weapon's name is a template such as "{{item}} " whose blanks are variables, themselves strings
        // (the base name lives in another table). Fill them in so the text reads as a name: "Short Bow", not "{{item}} ".
        // Strings carry small grammar tags the game interprets itself, such as "Sapling Bow[E]"; the server's own text drops them.
        string Resolve(StringInfo? info) =>
            System.Text.RegularExpressions.Regex.Replace(Expand(info, 0), @"\s*\[[A-Za-z]{1,4}\]", "").Trim();
        string Expand(StringInfo? info, int depth)
        {
            if (info is null || depth > 4) return "";
            var template = Lookup(info);
            if (!template.Contains("{{")) return template;
            var values = (info.variables ?? new()).Values
                .Select(v => Expand(v.valString, depth + 1)).Where(text => text.Trim().Length > 0).ToList();
            var next = 0;
            var filled = System.Text.RegularExpressions.Regex.Replace(template, @"\{\{[^}]*\}\}", _ => next < values.Count ? values[next++] : "");
            return System.Text.RegularExpressions.Regex.Replace(filled, @"\s+", " ").Trim();
        }
        var combat = document.RootElement.GetProperty("creatures").EnumerateArray()
            .Where(r => S(r, "entity") is { Length: > 0 })
            .GroupBy(r => Hex(S(r, "entity"))).ToDictionary(g => g.Key, g => g.Last());
        var npcProfiles = document.RootElement.GetProperty("npcDialogue").GetProperty("profiles").EnumerateArray()
            .Where(r => U(r, "entity") != 0)
            .GroupBy(r => U(r, "entity")).ToDictionary(g => g.Key, g => g.Last());
        var skipped = 0;
        var ownLooks = new HashSet<ulong>();
        // One placement row checked against the installed data, with the name the installed data gives it; null when the
        // 2002 game cannot show it.
        (WorldActor Actor, string Installed)? Place(JsonElement row)
        {
            var entity = Hex(S(row, "entity")); var visual = Hex(S(row, "visual")); var cell = Hex(S(row, "cell"));
            var cellRecord = (cell & 0xFFFF) < 0x100 ? (cell & 0xFFFF0000) | 0xFFFF : cell;
            if (!portal.contains(new DataId(entity)) || !cells.contains(new DataId(cellRecord))) return null;
            if (!qualities.TryGetValue(entity, out var quality))
            {
                quality = null;
                var id = new DataId(0x81000000 | (entity & 0xFFFFFF));
                if (portal.contains(id))
                    try { using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(id))); quality = new CBaseQualities(reader); }
                    catch (Exception) { /* Never apply a guessed quality layout. */ }
                qualities[entity] = quality;
            }
            if (quality is null) return null;
            // The look the capture saw, when the installed data has it; otherwise the object's own installed look. A later
            // client drew some 2002 objects with models the 2002 game does not have.
            var ownLook = false;
            // EXPERIMENT (ownlook): the object's own installed model first, in case the capture's id means another model in the Legions data.
            if (Experiment.Has("ownlook") && OwnVisual(portal, quality) is var own and not 0 && own != visual)
            {
                if (Experiment.Has("ownlogs")) Log.Info($"Own look: entity 0x{entity:X8} captured visual 0x{visual:X8}, own 0x{own:X8}");
                visual = own; ownLook = true;
            }
            else if (!portal.contains(new DataId(visual)))
            {
                visual = OwnVisual(portal, quality);
                if (visual == 0) return null;
                ownLook = true;
            }
            uint Stat(uint key, uint fallback) => quality.ints?.TryGetValue((IntStat)key, out var value) == true && value > 0 ? (uint)value : fallback;
            var storeTemplate = quality.dids?.TryGetValue((DataIdStat)312, out var storeDid) == true ? storeDid.id : 0;
            var storeGroup = quality.dids?.TryGetValue((DataIdStat)314, out var groupDid) == true ? groupDid.id : 0;
            var nativeName = quality.weenieDesc?.name;
            var installedName = Resolve(nativeName);
            var actor = new WorldActor {
                Id = LongHex(S(row, "iid")), Entity = entity, Visual = visual, Type = Stat(0x14, 1),
                At = new Placement(cell, F(row, "x"), F(row, "y"), F(row, "z"), 0),
                Orientation = [F(row, "qw", 1), F(row, "qx"), F(row, "qy"), F(row, "qz")],
                // Some string tables only redirect to missing records. Send the actor's fallback name in that case.
                Scale = F(row, "scale", 1), NativeName = installedName.Length > 0 ? nativeName : null,
                // A capture's "%hash%" name is an unresolved string reference, not a name.
                Name = S(row, "name") is { Length: > 0 } name && name != "-" && !name.StartsWith('%') ? name : installedName,
                Level = Stat(0x12E, 1), Maximum = Stat(0x100, 100), StoreTemplate = storeTemplate, StoreGroup = storeGroup
            };
            actor.SpawnAt = actor.At;
            if (actor.Scale is <= 0 or > 100 || !float.IsFinite(actor.Scale)) actor.Scale = 1;
            if (actor.Name.Length == 0) actor.Name = actor.IsCreature ? "Creature" : actor.IsPortal ? "Portal" : actor.IsNpc ? "Citizen" : "World object";
            if (combat.TryGetValue(entity, out var profile))
            {
                actor.Maximum = U(profile, "health", actor.Maximum); actor.Damage = U(profile, "damage", 5);
                actor.Xp = U(profile, "xp", 10); actor.Level = U(profile, "level", actor.Level);
                actor.Perception = F(profile, "perception"); actor.Homesick = F(profile, "homesick");
            }
            if (actor.IsNpc && npcProfiles.TryGetValue(entity, out var npcProfile) && npcProfile.TryGetProperty("topics", out var topics))
                actor.Topics = topics.EnumerateArray()
                    .Where(topic => S(topic, "kind") == "information_only")
                    .Select(topic => S(topic, "text"))
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .Select(text => text!)
                    .ToList();
            actor.Maximum = Math.Max(1, actor.Maximum); actor.Health = actor.Maximum;
            // What the object says about itself (stat 258): a teaching stone's lesson, a kingdom stone's purpose. The 2002
            // release left some stones with a developer placeholder, which is not repeated to players.
            var description = quality.stringInfos?.TryGetValue((StringInfoStat)258, out var described) == true ? Resolve(described) : "";
            actor.Description = description.StartsWith("DUMMY TEXT", StringComparison.OrdinalIgnoreCase) ? "" : description;
            if (!float.IsFinite(actor.At.X) || !float.IsFinite(actor.At.Y) || !float.IsFinite(actor.At.Z)) return null;
            if (ownLook) ownLooks.Add(actor.Id);
            return (actor, installedName);
        }
        foreach (var row in document.RootElement.GetProperty("objects").EnumerateArray())
        {
            if (Place(row) is { } placed) population.Actors.TryAdd(placed.Actor.Id, placed.Actor);
            else skipped++;
        }
        // Placements the captures saw of objects the 2002 game has (tools/prepare_content.py): only NPC-type ones, whose
        // installed name agrees with any name the capture gave them. The 2002 release has no vendors, trainers or
        // citizens at all; its NPCs are teaching stones, kingdom stones, altars, shrines and a few named characters.
        static string Plain(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"\s*\[[A-Za-z]{1,4}\]", "").Trim().ToLowerInvariant();
        var captured = new HashSet<ulong>();
        if (document.RootElement.TryGetProperty("capturedObjects", out var capturedRows))
            foreach (var row in capturedRows.EnumerateArray())
            {
                var placed = Place(row);
                // The vaults' own portals, each in its vault's entrance room on the surface: the place entries the glyphs open
                // (VaultGlyphs.cs). The captures name them ("Oriad Vault Dungeon"); the 2002 data has their rooms.
                if (placed is { Actor: { IsPortal: true } vaultPortal } && vaultPortal.Name.Contains(" Vault", StringComparison.OrdinalIgnoreCase))
                { population.Actors.TryAdd(vaultPortal.Id, vaultPortal); continue; }
                // The vaults' story shards, each in its vault's inner chamber (0.4.60): kept for VaultShards, by the capture's name.
                if (placed is { Actor: { Type: VaultShards.ShardType } shard } && S(row, "name") is { Length: > 0 } shardName &&
                    shardName.EndsWith(" Shard", StringComparison.OrdinalIgnoreCase) && DungeonCells.IsIndoor(shard.At.Cell))
                { shard.Name = shardName; shard.NativeName = null; population.CapturedShards.Add(shard); continue; }
                // The game's own mining stones the captures saw (0.4.75, MiningGameplay.cs): Crystal, Celestial Matter, Energy Lattice and
                // Dark Metal Mines, a Stone Quarry, outdoors and in dungeons; drawn with their own 2002 models (the captures' are later ones).
                if (placed is { Actor: var mine } && GameServer.MineKinds.ContainsKey(mine.Entity))
                {
                    mine.Name = GameServer.MineKinds[mine.Entity].Name; mine.NativeName = null;
                    if (population.Actors.TryAdd(mine.Id, mine)) population.Mines.Add(mine.Id);
                    continue;
                }
                if (placed is not { Actor: { IsNpc: true } actor, Installed: var installed }) continue;
                var given = S(row, "name");
                if (given is { Length: > 0 } && given != "-" && !given.StartsWith('%') && Plain(given) != Plain(installed)) continue;
                if (population.Actors.TryAdd(actor.Id, actor)) captured.Add(actor.Id);
            }
        // Each mine kind's own 2002 model, for the stones Kingsland places (MiningGameplay.PlaceMiningStones).
        foreach (var mineEntity in GameServer.MineKinds.Keys)
            if (portal.contains(new DataId(0x81000000 | (mineEntity & 0xFFFFFF))))
                try
                {
                    using var mineReader = new AC2Reader(new MemoryStream(portal.readFileBytes(new DataId(0x81000000 | (mineEntity & 0xFFFFFF)))));
                    population.MineLooks[mineEntity] = OwnVisual(portal, new CBaseQualities(mineReader));
                }
                catch (Exception) { /* a mine kind without a model is left out */ }
        population.NpcCoverage = NpcPopulation.Add(population.Actors, document.RootElement, portal, cells,
            row => Place(row)?.Actor, Resolve);
        population.Surfaces = new SurfacePlacement(portal, cells);
        foreach (var actor in population.Actors.Values)
        {
            // The captured height picks the surface only when a 2002 surface is near it; else the ground (SurfacePlacement.PlaceCaptured).
            if (population.Surfaces.PlaceCaptured(actor.At, out var lowered) is { } grounded)
            {
                if (grounded.Cell != actor.At.Cell || MathF.Abs(grounded.Z - actor.At.Z) > 0.01f) population.SurfaceAdjusted++;
                if (lowered > 0) population.SurfaceLowered.Add((actor.Id, actor.Name, lowered, grounded.Cell));
                actor.At = actor.SpawnAt = grounded;
            }
            else population.SurfaceUnresolved.Add(actor.Id);
        }
        // Merge overlapping reference snapshots of the same landmark or actor.
        var occupied = new Dictionary<(uint, uint, int, int, int), ulong>();
        foreach (var actor in population.Actors.Values.ToList())
        {
            var key = (actor.NpcSourceEntity != 0 ? actor.NpcSourceEntity : actor.Entity, actor.At.Cell,
                (int)(actor.At.X / 3), (int)(actor.At.Y / 3), (int)(actor.At.Z / 3));
            if (!occupied.TryAdd(key, actor.Id)) population.Actors.Remove(actor.Id);
        }
        // The live world's content updates (content/updates.json): new creature camps and dungeons, and clearings, before the
        // dungeons are found so a new one gets its portal in the halls and its warden like any other.
        population.Live = LiveWorld.Load(Path.Combine(AppContext.BaseDirectory, "content", "updates.json"));
        var liveDone = population.Live.ApplyPlacements(population, LiveWorld.Today, problem => Log.Warn("Live world: " + problem));
        // Captured creatures whose own entity the 2002 data lacks, by the name of a 2002 creature (WorldPopulation.Populace.cs).
        population.RestoredByName = RestoreByName(population, document.RootElement, portal, cells, combat);
        // Then the new dungeons of kinds only those restored creatures have (the Hovel's Gatherers and Filth King).
        var liveLate = population.Live.ApplyDeferredDungeons(population, problem => Log.Warn("Live world: " + problem));
        if (population.Live.Updates.Count > 0)
            Log.Info($"Live world: {population.Live.Arrived(LiveWorld.Today).Count()} of {population.Live.Updates.Count} content update(s) have arrived " +
                     $"(today {LiveWorld.Today:yyyy-MM-dd}); {liveDone.Camps} new creature camp(s) with {liveDone.Creatures + liveLate.Creatures} creature(s) in all, " +
                     $"{liveDone.Dungeons + liveLate.Dungeons} new dungeon(s), {liveDone.Cleared} creature(s) cleared away.");
        foreach (var actor in population.Actors.Values)
        {
            var block = actor.At.Cell >> 16;
            if (!population._blocks.TryGetValue(block, out var list)) population._blocks[block] = list = new();
            list.Add(actor);
        }
        // The rooms of every dungeon something is placed in, for distances, sight and chases underground.
        var underground = population.Actors.Values.Where(actor => DungeonCells.IsIndoor(actor.At.Cell)).Select(actor => actor.At.Cell >> 16).ToHashSet();
        // Include configured vault entrance rooms even if the later capture's portal definition is unavailable in 2002.
        underground.UnionWith(VaultGlyphs.EntranceLandblocks(Path.Combine(AppContext.BaseDirectory, "content", "glyphs.json")));
        // And the vaults' inner chambers, where their shards stand (VaultShards).
        underground.UnionWith(population.CapturedShards.Select(s => s.At.Cell >> 16));
        population.Dungeons = DungeonCells.Load(cells, underground);
        foreach (var row in document.RootElement.GetProperty("routes").EnumerateArray())
        {
            if (!population.Actors.TryGetValue(LongHex(S(row, "portal")), out var actor) || !actor.IsPortal) continue;
            var cell = Hex(S(row, "dest_cell"));
            var record = (cell & 0xFFFF) < 0x100 ? (cell & 0xFFFF0000) | 0xFFFF : cell;
            if (!cells.contains(new DataId(record))) continue;
            var destination = new Placement(cell, F(row, "dest_x"), F(row, "dest_y"), F(row, "dest_z"), (byte)U(row, "heading"));
            actor.Destination = population.Surfaces.NearestGround(destination) ?? destination;
            actor.RequiredLevel = U(row, "level", 1);
        }
        // Portals into every dungeon from a hall beside each town, and out again (content/dungeons.json).
        population.DungeonList = DungeonPortals.Add(population, portal, cells, Path.Combine(AppContext.BaseDirectory, "content", "dungeons.json"));
        // Vault glyphs: made from the 2002 Test Glyph, dropped by the creatures the data says hoard them, opening the vaults' portals.
        population.Glyphs = VaultGlyphs.Load(population, portal, Path.Combine(AppContext.BaseDirectory, "content", "glyphs.json"));
        population.QuestToken = population.Glyphs.Template ?? QuestTokenOf(portal);
        // The game's own Story scenes (the vault shards' visions): their pictures, music and text keys (StoryScenes.cs).
        population.Scenes = StoryScenes.Load(portal);
        // Quiet dungeons and vaults given creatures, now their portals and the vaults' routes are known (WorldPopulation.Populace.cs).
        FillQuietInteriors(population);
        // Quest sites reserve their space before camps are generated around unoccupied land.
        if (QuestPlaces.Place(population, Path.Combine(AppContext.BaseDirectory, "content", QuestPlaces.Origin), portal, Resolve) > 0)
        {
            var placed = population.Actors.Values.Where(a => a.IsNpc && a.NpcOrigin == QuestPlaces.Origin).Select(NpcIdentity).ToHashSet();
            var coverage = population.NpcCoverage;
            var unplaced = coverage.Unplaced.Where(entry => !placed.Contains(entry.Entity)).ToArray();
            population.NpcCoverage = coverage with
            {
                Unplaced = unplaced,
                Represented = coverage.Represented + coverage.Unplaced.Count - unplaced.Length,
                Gathered = population.Actors.Values.Count(a => a.IsNpc && a.NpcOrigin.StartsWith("authored gathering", StringComparison.Ordinal))
            };
        }
        // Enemies of the right level over all the land where none live yet, now every town, portal and hall is placed.
        population.WildAdded = FillWilderness(population);
        // And guards outside every vault's door, which the wilderness leaves alone for its portal (WorldPopulation.Populace.cs).
        var guards = GuardVaultDoors(population);
        Log.Info($"Enemies: {population.RestoredByName} captured creatures restored by the name of a 2002 creature, " +
                 $"{population.RestoredByKin.Count} as their kin ({string.Join(", ", population.RestoredByKin.Take(6).Select(k => $"{k.Name} as {k.Kin}"))}" +
                 $"{(population.RestoredByKin.Count > 6 ? ", ..." : "")}); " +
                 $"{population.Filled.Values.Sum()} creatures added to {population.Filled.Count} quiet dungeons and vaults " +
                 $"(about one for every {RoomsPerCreature} rooms; arrival rooms kept clear){(population.Filled.TryGetValue(0x00DE, out var arwicVault) ? $"; the Arwic Vault {arwicVault}" : "")}; " +
                 $"{guards} guards outside {population.Guarded.Count} vault doors{(population.Guarded.TryGetValue("Arwic Vault Dungeon", out var arwicDoor) ? $" (the Arwic Vault's {arwicDoor})" : "")}.");
        using var scriptReader = portal.getFileReader(new DataId(0x56000005));
        var scriptNames = new WLib(scriptReader, SectionType.VTable).byteStream.vTable.packageNameToType
            .GroupBy(p => (uint)p.Value).ToDictionary(g => g.Key, g => g.First().Key);
        foreach (var row in document.RootElement.GetProperty("skills").EnumerateArray())
        {
            var id = Hex(S(row, "id")); var record = new DataId(Hex(S(row, "record")));
            if (!portal.contains(record)) continue;
            try {
                var definition = SkillDefinition.Read(portal.readFileBytes(record), id, Resolve, scriptNames.GetValueOrDefault(record.id & 0xFFFF, ""));
                if (definition is not null) population.Skills.TryAdd(id, definition);
            } catch (Exception) { /* An unsupported native skill is withheld. */ }
        }
        // The effect records the skills' lists name (target and user effects): heals, damage, over time, stuns. The Legions data's
        // effects are AC2RE's layout, not the 2002 one (SkillEffect.ReadLegions, build 235); an effect a Legions skill needs first
        // that is none of those kinds is kept as its opening marker, so the skill before it can leave it.
        var legionsData = population.Skills.Values.Any(s => s.Legions);
        var neededFirst = population.Skills.Values.SelectMany(s => s.RequiredEffects).ToHashSet();
        foreach (var effectRecord in population.Skills.Values.SelectMany(s => s.TargetEffects.Concat(s.UserEffects).Concat(s.RequiredEffects).Concat(s.BarringEffects)).Distinct())
        {
            var record = new DataId(effectRecord);
            if (!portal.contains(record)) continue;
            try
            {
                if (WState.Read(portal.readFileBytes(record)) is { Count: > 0 } effectMembers &&
                    (legionsData
                        ? SkillEffect.ReadLegions(effectRecord, effectMembers) ??
                          (neededFirst.Contains(effectRecord) ? SkillEffect.LegionsMarker(effectRecord, effectMembers) : null)
                        : SkillEffect.Read(effectRecord, effectMembers)) is { } effect)
                    population.Effects[effectRecord] = effect;
            }
            catch (Exception) { /* an effect this server cannot read is simply not applied */ }
        }
        // Each skill names its own advancement table (what a skill must have spent to reach each rank); read them
        // from the installed data rather than trusting a table from a different build.
        foreach (var curve in population.Skills.Values.Select(skill => skill.Curve).Where(curve => curve != 0).Distinct())
        {
            var record = new DataId(curve);
            if (!portal.contains(record)) continue;
            try
            {
                if (MODAC2.Server.SkillAdvancement.Read(curve, portal.readFileBytes(record)) is { } table)
                    population.SkillAdvancement[curve] = table;
            }
            catch (Exception) { /* A damaged table leaves its skills unraisable. */ }
        }
        var creatureEntities = population.Actors.Values.Where(actor => actor.IsCreature).Select(actor => actor.Entity).ToHashSet();
        // A giver is known by its own identity: a reconstructed NPC carries a compatible 2002 entity on the wire and its
        // original one on the server (NpcSourceEntity), and hunts name the original.
        var npcEntities = population.Actors.Values.Where(actor => actor.IsNpc).Select(NpcIdentity).ToHashSet();
        foreach (var row in document.RootElement.GetProperty("huntQuests").EnumerateArray())
        {
            var npc = U(row, "npc");
            var targets = row.GetProperty("targets").EnumerateArray()
                .Select(value => uint.TryParse(value.ToString(), out var id) ? id : 0)
                .Where(id => id != 0).Distinct().ToArray();
            if (npc == 0 || !npcEntities.Contains(npc) || targets.Length == 0) continue;
            var quest = new HuntQuest(
                U(row, "id"), npc, S(row, "title") ?? "Hunt", S(row, "text") ?? "",
                U(row, "goal"), U(row, "level"), U(row, "prerequisite"), U(row, "limit_seconds"),
                U(row, "repeat_seconds"), U(row, "xp_basis_points"), U(row, "xp_cap"), targets);
            // A hunt for creatures the 2002 world does not have waits for a stand-in (GameServer.ActivateNpcs).
            if (targets.Any(creatureEntities.Contains)) population.HuntQuests.Add(quest);
            else population.HuntsWithoutTargets.Add(quest);
        }
        var lootItems = new Dictionary<uint, SavedItem>();
        foreach (var row in document.RootElement.GetProperty("lootItems").EnumerateArray())
        {
            var entity = Hex(S(row, "entity")); var visual = Hex(S(row, "visual"));
            if (entity == 0 || visual == 0 || !portal.contains(new DataId(entity)) || !portal.contains(new DataId(visual))) continue;
            var id = new DataId(0x81000000 | (entity & 0xFFFFFF));
            if (!portal.contains(id)) continue;
            try
            {
                using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(id)));
                var quality = new CBaseQualities(reader);
                uint Stat(uint key, uint fallback) => quality.ints?.TryGetValue((IntStat)key, out var value) == true && value >= 0 ? (uint)value : fallback;
                var name = Resolve(quality.weenieDesc?.name);
                if (string.IsNullOrWhiteSpace(name)) name = S(row, "name") ?? "Item";
                var item = new SavedItem {
                    Entity = entity, Visual = visual, Name = name, NativeName = quality.weenieDesc?.name,
                    Icon = quality.weenieDesc?.iconDid.id ?? 0,
                    Implement = Stat(4000, 0), Mask = Stat(0x113, 0), Hand = Stat(0x114, 1), CombatMode = Stat(602, 0),
                    Preferred = Stat(0x11A, 0), Secondary = Stat(0x115, 0), Precluded = Stat(283, 0),
                    Worn = WornTable(portal, entity),
                    // The item's own description says which species can use it ("usable by Humans and Lugians").
                    UsableBy = ItemSpecies.UsableBy(DescriptionOf(quality, Resolve))
                };
                lootItems.TryAdd(entity, item);
                population.ItemTemplates.TryAdd(entity, item);
                if ((item.Mask & 0x7FF) != 0) population.TradeableItems.Add(entity);
            }
            catch (Exception) { /* Do not offer an item whose installed qualities cannot be read. */ }
        }
        var incompleteLoot = 0;
        foreach (var row in document.RootElement.GetProperty("lootBundles").EnumerateArray())
        {
            var entity = Hex(S(row, "monster"));
            var weight = U(row, "observed_count");
            var ids = S(row, "items")?.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .ToArray() ?? [];
            if (entity == 0 || weight is 0 or > 100000 || ids.Length is 0 or > 32 || ids.Any(id => !lootItems.ContainsKey(id)))
            { incompleteLoot++; continue; }
            if (!population.LootBundles.TryGetValue(entity, out var bundles)) population.LootBundles[entity] = bundles = [];
            bundles.Add(new ObservedLootBundle(weight, ids.Select(id => lootItems[id]).ToArray()));
        }
        // Kingsland's rule for the creatures the captures never saw drop anything (your report: "creatures have no loot"): they
        // drop from their kin's table, a kind with one whose name shares a word with theirs ("Tanglefoot Vermin", "Brave
        // Crawlspace Vermin"), nearest in level; with no kin, from the kind with a table nearest their level.
        static HashSet<string> NameWords(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2 && !LootKinIgnored.Contains(w)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tabled = population.Actors.Values.Where(a => a.IsCreature && population.LootBundles.ContainsKey(a.Entity))
            .GroupBy(a => a.Entity).Select(g => (Entity: g.Key, Words: NameWords(g.First().Name), Level: g.Min(a => a.Level))).ToList();
        var byKin = 0;
        foreach (var kind in population.Actors.Values.Where(a => a.IsCreature && !population.LootBundles.ContainsKey(a.Entity)).GroupBy(a => a.Entity))
        {
            var sample = kind.First(); var words = NameWords(sample.Name);
            int Apart((uint Entity, HashSet<string> Words, uint Level) t) => Math.Abs((int)t.Level - (int)sample.Level);
            var kin = tabled.Where(t => t.Words.Overlaps(words)).OrderBy(Apart).ThenBy(t => t.Entity).FirstOrDefault();
            if (kin.Entity != 0) byKin++;
            else kin = tabled.OrderBy(Apart).ThenBy(t => t.Entity).FirstOrDefault();
            if (kin.Entity != 0) population.LootKin[kind.Key] = kin.Entity;
        }
        population.LootByKinKinds = byKin;
        foreach (var (race, definitions) in new (SpeciesType, (uint Entity, uint Visual, uint Implement)[])[] {
            // The Human staff is the Apprentice Staff that is a stave (0x47000F0A, implement 0x40000), the one Mind Lash takes: the other
            // Apprentice Staff, 0x470007E0, is an orb (0x200000), so the game kept Mind Lash under its white grid on the quickslot bar
            // (1.0.1, your "the skills are locked on white grid"). Visual 0: the definition's own.
            (SpeciesType.Human, [(0x470007EE, 0x1F0004F8, 2), (0x470007ED, 0x1F000063, 4), (0x47000F0A, 0, 0x40000)]),
            (SpeciesType.Lugian, [(0x47000809, 0x1F000057, 2), (0x47000807, 0x1F000321, 0x1000), (0x47000808, 0x1F000618, 0x40000)]),
            (SpeciesType.Tumerok, [(0x470007F5, 0x1F0002B9, 2), (0x470007F6, 0x1F0002AE, 0x8000), (0x470007F7, 0x1F00005D, 8)])
        }) {
            population.Weapons[race] = new();
            foreach (var (entity, visual, implement) in definitions) {
                var qualityId = new DataId(0x81000000 | (entity & 0xFFFFFF));
                if (!portal.contains(new DataId(entity)) || visual != 0 && !portal.contains(new DataId(visual)) || !portal.contains(qualityId)) continue;
                try {
                    using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(qualityId)));
                    var quality = new CBaseQualities(reader);
                    var drawn = visual != 0 ? visual : OwnVisual(portal, quality);
                    if (drawn == 0 || !portal.contains(new DataId(drawn))) continue;
                    population.Weapons[race].Add(new SavedItem { Entity = entity, Visual = drawn, Implement = implement,
                        Mask = (uint)(quality.ints?.GetValueOrDefault((IntStat)0x113, 0x40) ?? 0x40),
                        Hand = (uint)(quality.ints?.GetValueOrDefault((IntStat)0x114, 1) ?? 1), Name = Resolve(quality.weenieDesc?.name),
                        CombatMode = (uint)(quality.ints?.GetValueOrDefault((IntStat)602, 0) ?? 0),
                        NativeName = quality.weenieDesc?.name, Icon = quality.weenieDesc?.iconDid.id ?? 0,
                        Preferred = (uint)(quality.ints?.GetValueOrDefault((IntStat)0x11A, 0x40) ?? 0x40),
                        Secondary = (uint)(quality.ints?.GetValueOrDefault((IntStat)0x115, 0) ?? 0),
                        UsableBy = ItemSpecies.UsableBy(DescriptionOf(quality, Resolve)) });
                    var weapon = population.Weapons[race][^1];
                    population.ItemTemplates.TryAdd(entity, weapon);
                    population.TradeableItems.Add(entity);
                } catch (Exception) { /* Do not grant an incompatible item. */ }
            }
        }
        if (population.HealthPotion is { } potion) population.ItemTemplates.TryAdd(potion.Entity, potion);
        LoadWearables(population, portal, Resolve);
        // MODAC2_DIAG_NAMES=PATTERN: every definition whose name matches (its entity, type and visual), for finding objects to place.
        if (Environment.GetEnvironmentVariable("MODAC2_DIAG_NAMES") is { Length: > 0 } namePattern)
        {
            var wanted = new System.Text.RegularExpressions.Regex(namePattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            foreach (var did in portal.dids.Where(d => d.id >> 24 == 0x81))
            {
                try
                {
                    using var nameReader = new AC2Reader(new MemoryStream(portal.readFileBytes(did)));
                    var quality = new CBaseQualities(nameReader);
                    var named = Resolve(quality.weenieDesc?.name);
                    if (named.Length == 0 || !wanted.IsMatch(named)) continue;
                    uint Stat(uint key) => quality.ints?.TryGetValue((IntStat)key, out var v) == true ? (uint)v : 0;
                    Log.Info($"Named: {named} | 0x{0x47000000 | (did.id & 0xFFFFFF):X8} | type 0x{Stat(0x14):X} | visual 0x{OwnVisual(portal, quality):X8} | icon 0x{quality.weenieDesc?.iconDid.id ?? 0:X8}");
                }
                catch (Exception) { }
            }
        }
        population.ItemProperties = RetailItemProperties.Load(portal, Resolve);
        foreach (var (entity, trait) in CraftCatalog.ReadTraits(portal)) population.MaterialTraits[entity] = trait;
        population.Crafting = CraftCatalog.Load(portal, Resolve, entity => population.CraftItem(portal, entity, Resolve));
        population.Emotes = EmoteCatalog.Load(portal, Resolve);
        population.Treasure = TreasureCatalog.Load(portal, entity => population.CraftItem(portal, entity, Resolve));
        population.RetailQuests = MODAC2.Server.RetailQuests.Load(portal, Resolve);
        foreach (var template in population.ItemTemplates.Values)
        {
            var qualityId = new DataId(0x81000000 | (template.Entity & 0xFFFFFF));
            if (!portal.contains(qualityId)) continue;
            try
            {
                using var qr = portal.getFileReader(qualityId);
                var itemQualities = new CBaseQualities(qr);
                template.Requirements = EquipmentRequirements.Read(itemQualities);
                template.ShieldCombatMode = (uint)(itemQualities.ints?.GetValueOrDefault(IntStat.Weapon_WithShieldStance) ?? 0);
            }
            catch (Exception) { /* Unsupported item metadata remains unavailable. */ }
        }
        var merchantOffers = 0;
        foreach (var actor in population.Actors.Values.Where(actor => actor.IsNpc && actor.StoreTemplate != 0))
        {
            var id = new DataId(actor.StoreTemplate);
            if (!portal.contains(id)) continue;
            try
            {
                var words = portal.readFileBytes(id).Chunk(4).Where(bytes => bytes.Length == 4)
                    .Select(bytes => BitConverter.ToUInt32(bytes)).ToArray();
                for (var i = 0; i + 9 < words.Length; i++)
                {
                    if (words[i] != 0x380F0000 || words[i + 1] != 8) continue;
                    var definition = words[i + 3];
                    var price = BitConverter.UInt32BitsToSingle(words[i + 5]);
                    var currency = words[i + 7];
                    if (currency != 0x47001108 || !float.IsFinite(price) || price <= 0 || price > 1_000_000_000 ||
                        !population.ItemTemplates.TryGetValue(definition, out var item)) continue;
                    actor.StoreOffers.Add(new StoreOffer(definition, Math.Ceiling(price), item.Name));
                }
                merchantOffers += actor.StoreOffers.Count;
            }
            catch (Exception) { actor.StoreOffers.Clear(); /* An unknown store record is not exposed. */ }
        }
        // The Legions data's vendors (0.5.4): each keeps a store group (stat 314), a named list of store templates ("Mined Traits":
        // Crystal, Iron, Silver ...), and a template says which items belong on its shelf, here by naming them. Retail vendors
        // sold what players had sold to them, so the data holds neither stock nor prices: Kingsland stocks each shelf with the
        // items it names and asks its own price by the kind of store.
        var groups = new Dictionary<uint, (string Title, List<StoreOffer> Offers)>();
        foreach (var actor in population.Actors.Values.Where(actor => actor.IsNpc && actor.StoreGroup != 0))
        {
            if (!groups.TryGetValue(actor.StoreGroup, out var group))
            {
                group = ("", new List<StoreOffer>());
                try
                {
                    var id = new DataId(actor.StoreGroup);
                    if (portal.contains(id) && WState.Read(portal.readFileBytes(id)) is { Count: > 1 } members)
                    {
                        var title = PlainTitle(members.Where(m => m.Text is not null).Select(m => Resolve(m.Text)).FirstOrDefault() ?? "");
                        var price = StorePrice(title);
                        var shelves = members.LastOrDefault(m => m.Native is { Length: > 1 })?.Native ?? [];
                        foreach (var shelf in shelves.Skip(1).Where(shelf => shelf >> 24 == 0x6F && portal.contains(new DataId(shelf))))
                        {
                            if (WState.Read(portal.readFileBytes(new DataId(shelf))) is not { Count: > 1 } template) continue;
                            foreach (var entity in template.Where(m => m.Native is { Length: > 1 } && m.Native.Skip(1).All(e => e >> 24 == 0x47))
                                         .SelectMany(m => m.Native!.Skip(1)))
                                if (group.Offers.All(o => o.Definition != entity) && population.InstalledItem(portal, entity, Resolve) is { Name.Length: > 0 } item &&
                                    !item.Name.Contains("template", StringComparison.OrdinalIgnoreCase))
                                    group.Offers.Add(new StoreOffer(entity, price, item.Name));
                        }
                        group = (title, group.Offers.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList());
                    }
                }
                catch (Exception) { group = ("", new List<StoreOffer>()); /* An unknown store record is not exposed. */ }
                groups[actor.StoreGroup] = group;
            }
            actor.StoreTitle = group.Title;
            if (actor.StoreOffers.Count > 0 || group.Offers.Count == 0) continue;
            actor.StoreOffers.AddRange(group.Offers);
            merchantOffers += group.Offers.Count;
        }
        if (groups.Count > 0)
            Log.Info($"Legions stores: {population.Actors.Values.Count(a => a.StoreGroup != 0)} placed vendors keep {groups.Count} store groups from the installed data " +
                $"({string.Join(", ", groups.Values.Where(g => g.Title.Length > 0).GroupBy(g => g.Title).Select(g => $"{g.Key} {g.Max(x => x.Offers.Count)}"))}: items named by the data; " +
                "weapon, armour and shield stores name kinds and levels, stocked by NPC life). Prices are Kingsland's.");
        Log.Info($"Population: {population.Actors.Count} compatible placements ({population.Actors.Values.Count(a => a.IsCreature)} creatures, {population.Actors.Values.Count(a => a.IsNpc)} NPCs, {population.Actors.Values.Count(a => a.IsPortal)} portals); {skipped} incompatible rows skipped; " +
                 $"{captured.Count(population.Actors.ContainsKey)} NPC placements from the captures ({population.Actors.Values.Count(a => a.IsNpc && a.Description.Length > 0)} NPCs with their own text); " +
                 $"{ownLooks.Count(population.Actors.ContainsKey)} drawn with their own installed look because the capture's model is not in this game's data.");
        Log.Info($"NPC coverage: {population.NpcCoverage.Represented}/{population.NpcCoverage.Definitions} definitions placed; " +
                 $"{population.Actors.Values.Count(a => a.IsNpc && a.RebuiltNpc)} compatible reconstructions; " +
                 $"{population.NpcCoverage.Gathered} definitions given authored town gathering locations; " +
                 $"{population.NpcCoverage.Conflicts} conflicting reference placements withheld; " +
                 $"{population.NpcCoverage.Withheld.Count} installed definitions not placed because the game cannot run their class as an NPC " +
                 $"({string.Join(", ", population.NpcCoverage.Withheld.Select(w => $"{NpcPopulation.Plain(w.Name)} 0x{w.Entity:X8}"))}); " +
                 $"{population.NpcCoverage.Unplaced.Count} installed objects with no recorded place left out instead of crowding a town " +
                 $"({string.Join(", ", population.NpcCoverage.Unplaced.GroupBy(u => NpcPopulation.Plain(u.Name)).OrderByDescending(g => g.Count()).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key))}).");
        var raisable = population.Skills.Values.Count(skill => !skill.CannotRaise && population.SkillAdvancement.ContainsKey(skill.Curve));
        Log.Info($"Skills: {population.Skills.Count} native definitions, {population.SkillAdvancement.Count} advancement tables read from the installed data ({raisable} skills can be raised with experience); {population.Actors.Values.Count(a => a.Destination is not null)} checked portal destinations.");
        var bySpecies = population.ItemTemplates.Values.Where(i => i.UsableBy.Length > 0).ToList();
        Log.Info($"Weapons by species: {bySpecies.Count} item definitions name in their own text which species can use them" +
                 (bySpecies.Count > 0 ? $" (for example {bySpecies[0].Name}: {ItemSpecies.Plural(bySpecies[0].UsableBy)})." : "."));
        var withEffects = population.Skills.Values.Count(s => s.TargetEffects.Concat(s.UserEffects).Any(population.Effects.ContainsKey));
        Log.Info($"Skill effects: {population.Effects.Count} effect records applied from the installed data " +
                 $"({population.Effects.Values.Count(e => e.Kind == EffectKind.InstantVital)} instant, " +
                 $"{population.Effects.Values.Count(e => e.Kind == EffectKind.VitalOverTime)} over time, " +
                 $"{population.Effects.Values.Count(e => e.Kind == EffectKind.Stun)} stuns, " +
                 $"{population.Effects.Values.Count(e => e.Kind == EffectKind.Modifier)} modifiers, " +
                 $"{population.Effects.Values.Count(e => e.Kind == EffectKind.Opening)} openings), used by {withEffects} skills.");
        Log.Info($"Hunts: {population.HuntQuests.Count} authored quests have a loaded giver and at least one loaded target creature; " +
                 $"{population.HuntsWithoutTargets.Count} more have a giver but hunt creatures the 2002 world does not have.");
        Log.Info($"Loot: {population.LootBundles.Count} observed creature tables with installed item definitions; {incompleteLoot} incomplete bundles withheld. Captured frequencies are not retail drop odds.");
        Log.Info($"Loot by kin (Kingsland's rule): {population.LootKin.Count} creature kinds the captures never saw drop anything " +
                 $"({population.Actors.Values.Count(a => a.IsCreature && population.LootKin.ContainsKey(a.Entity))} placed creatures) drop from " +
                 $"their kin's table ({population.LootByKinKinds} kinds by a shared name, the rest by level); " +
                 $"{population.Actors.Values.Count(a => a.IsCreature && !population.LootBundles.ContainsKey(a.Entity) && !population.LootKin.ContainsKey(a.Entity))} creatures drop nothing.");
        Log.Info($"Consumables: development health potion {(population.HealthPotion is null ? "disabled" : "enabled after exact DAT validation")}; Kingsland's own draughts, kits and meals come from content/consumables.json.");
        // A landblock's indoor cells are a dungeon's rooms when the portal hall leads there or nothing stands outdoors in it;
        // otherwise they are buildings on the surface (the vaults' entrance rooms, each the one indoor cell of its landblock).
        var outdoorBlocks = population.Actors.Values.Where(a => !DungeonCells.IsIndoor(a.At.Cell)).Select(a => a.At.Cell >> 16).ToHashSet();
        DungeonLandblocks = underground.Where(b => !outdoorBlocks.Contains(b) || population.DungeonList.Any(d => d.Landblock == b)).ToHashSet();
        SurfaceRooms = population.Glyphs.Vaults.Where(v => v.Entrance is not null).Select(v => v.Entrance!.At.Cell).ToHashSet();
        // Rooms one walks into from the street (a building or cave mouth in a landblock that also has a dungeon) see the street:
        // taking everything outside from view on the step in crashed the game under an open examine panel (30 November 01:11).
        var walkIn = population.Dungeons.OpenToOutdoors();
        SurfaceRooms.UnionWith(walkIn);
        Log.Info($"Sight: {walkIn.Count} rooms in the dungeons' landblocks open onto the outdoors (buildings, cave mouths) and see the street.");
        Log.Info($"Sight: in {DungeonLandblocks.Count} landblocks the indoor cells are dungeons, cut off from the outdoors; elsewhere they are " +
                 $"buildings' rooms, which see the street and are seen from it ({underground.Count - DungeonLandblocks.Count} of them hold something).");
        Log.Info($"Dungeons: {underground.Count} landblocks with something placed underground ({population.Dungeons.Count} rooms read from the installed data), " +
                 $"{population.Actors.Values.Count(a => a.IsCreature && DungeonCells.IsIndoor(a.At.Cell))} creatures and {population.Actors.Values.Count(a => a.IsNpc && DungeonCells.IsIndoor(a.At.Cell))} NPCs in them; " +
                 $"{population.DungeonList.Count} dungeons have a portal in {population.DungeonList.SelectMany(d => d.Entrances).Select(e => e.Hall).Distinct().Count()} portal hall(s) and an exit back.");
        Log.Info($"Apparel: {population.Wearables.Count} wearable item definitions ({population.Wearables.Values.Count(w => w.Worn is not null)} with a worn look by species), " +
                 $"{population.LootBundles.Values.SelectMany(b => b).SelectMany(b => b.Items).Select(i => i.Entity).Distinct().Count(e => population.Wearables.ContainsKey(e))} of them in creature loot.");
        // People placed more than once under one name (your "there's more than 1 Orven and Adaro").
        var twice = population.Actors.Values.Where(a => a.IsNpc).GroupBy(a => NpcPopulation.Plain(a.Name), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key} x{g.Count()} [{string.Join(", ", g.Select(a => $"0x{NpcIdentity(a):X8} {a.NpcOrigin} 0x{a.At.Cell:X8}"))}]").Take(40).ToList();
        Log.Info($"NPC names placed more than once: {twice.Count} ({NpcPopulation.Twins} placements of the same person by two packs removed): {string.Join("; ", twice)}.");
        // Head pieces and who can wear them (for authored rewards such as a quest's crown).
        var heads = population.Wearables.Where(p => (p.Value.Mask & 0x401) != 0)
            .Select(p => $"{p.Value.Name} 0x{p.Key:X8} slots 0x{p.Value.Mask:X} ({(p.Value.Worn is { Count: > 0 } w ? Apparel.Wearers(w) : "no worn look")})").Take(16).ToList();
        Log.Info($"Apparel, head and neck: {heads.Count}: {string.Join("; ", heads)}.");
        // Every head piece (slot 0x1) with a worn look, by wearer (9 December 2026: choosing each species' starting hat from the Legions data).
        var headLooks = population.Wearables.Where(p => (p.Value.Mask & 0x1) != 0 && p.Value.Worn is { Count: > 0 })
            .Select(p => $"{p.Value.Name} 0x{p.Key:X8} ({Apparel.Wearers(p.Value.Worn!)}; keys {string.Join(",", p.Value.Worn!.Keys.Select(k => k.ToString("X")))})").ToList();
        Log.Info($"Head pieces with a worn look: {headLooks.Count}: {string.Join("; ", headLooks)}.");
        Log.Info($"DAT vendors: {population.Actors.Values.Count(actor => actor.StoreOffers.Count > 0)} installed NPC stores with {merchantOffers} supported offers.");
        var treasure = population.Treasure;
        Log.Info($"Treasure: {treasure.BaseItems} item definitions the data can draw ({treasure.Weapons.Count} weapons, {treasure.Armour.Count} pieces of armour " +
                 $"and clothing, {treasure.Shields.Count} shields, {treasure.Jewelry.Count} jewels) in {TreasureCatalog.Grades.Length} grades: " +
                 $"{treasure.Entries} kinds of loot, rolled on top of the observed tables (Kingsland's rule).");
        var retail = population.RetailQuests;
        Log.Info($"Retail quests: {retail.Count} of Asheron's Call 2's own quests in the installed data ({retail.Count(q => q.Kind == RetailQuestKind.Hunt)} hunts, " +
                 $"{retail.Count(q => q.Kind == RetailQuestKind.Boss)} bosses to slay, {retail.Count(q => q.Kind == RetailQuestKind.Shard)} shards, " +
                 $"{retail.Count(q => q.Kind == RetailQuestKind.Unknown && q.Journal.Any(j => j.Length > 0))} whose journal asks for something Kingsland has no rule for, " +
                 $"{retail.Count(q => q.Journal.All(j => j.Length == 0))} whose journal text this data lacks); {retail.Sum(q => q.Phases)} journal lines.");
        population.Animations = AnimationCatalog.Load(portal, population.Actors.Values.Select(a => a.Visual)
            .Concat(new uint[] { 0x1F000023, 0x1F000024, 0x1F000025, 0x1F000079, 0x1F000026, 0x1F00007A }));
        population.Surfaces.Freeze(population.Actors.Values.SelectMany(a => a.Destination is { } d ? new[] { a.At, d } : new[] { a.At }));
        Log.Info($"Surfaces: {population.SurfaceAdjusted} placements corrected to installed terrain or collision floors; " +
                 $"{population.Surfaces.DecodedMeshes} room meshes decoded; {population.Surfaces.UnsupportedMeshes} unsupported meshes; " +
                 $"{population.SurfaceUnresolved.Count} placements retain their recorded position because no verified standing surface was found.");
        var broughtDown = population.SurfaceLowered;
        Log.Info($"Surfaces, right ground: {broughtDown.Count} captured placements whose height no 2002 surface matches now stand on the ground " +
                 $"instead of the roof, rock or treetop nearest that height ({broughtDown.Count(l => population.Actors.TryGetValue(l.Id, out var a) && a.IsNpc)} people, " +
                 $"{broughtDown.Count(l => population.Actors.TryGetValue(l.Id, out var a) && a.IsCreature)} creatures); the most: " +
                 string.Join(", ", broughtDown.OrderByDescending(l => l.Metres).Take(5).Select(l => $"{l.Name} {l.Metres:0.0} m at 0x{l.Cell:X8}")) + ".");
        // The map's own notes (CMapNoteDesc, 0x5900F000 and up): the named places the game marks on its map, for telling where a
        // teleport lands ("near the Ruins of Old Cragstone").
        foreach (var id in portal.dids.Where(d => d.id >= 0x5900F000 && d.id <= 0x59FFFFFF))
        {
            try
            {
                using var reader = portal.getFileReader(id); var notes = new CMapNoteDesc(reader);
                foreach (var row in notes.rows)
                    if (LookupIn(notes.stringTableDid.id, row.stringId, 0) is { Length: > 0 } name)
                        population.MapNoteRows.Add((System.Text.RegularExpressions.Regex.Replace(name, @"\s*\[[A-Za-z]{1,4}\]", "").Trim(), row.x, row.y));
            }
            catch (Exception) { /* a note list this server cannot read is left out */ }
        }
        Log.Info($"Map notes: {population.MapNoteRows.Count} named places from the game's map.");
        // The vaults' shards (0.4.59): the 2002 data's own "… Shard" objects, with their model and their own words (stat 258).
        foreach (var id in portal.dids.Where(d => d.id >> 24 == 0x47))
        {
            var qualityId = new DataId(0x81000000 | (id.id & 0xFFFFFF));
            if (!portal.contains(qualityId)) continue;
            try
            {
                using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(qualityId)));
                var quality = new CBaseQualities(reader);
                var name = Resolve(quality.weenieDesc?.name);
                if (!name.EndsWith("Shard", StringComparison.OrdinalIgnoreCase) && !name.Contains("Crystal", StringComparison.OrdinalIgnoreCase)) continue;
                var words = quality.stringInfos?.TryGetValue((StringInfoStat)258, out var described) == true ? Resolve(described) : "";
                population.ShardDefinitions.Add((id.id, name, OwnVisual(portal, quality), words));
                if (Environment.GetEnvironmentVariable("MODAC2_DIAG_SHARDTEXT") == "1" && name.EndsWith("Shard", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var (key, info) in quality.stringInfos ?? new())
                        Log.Info($"SHARDTEXT {name} string {(uint)key}: {Resolve(info).Replace("\n", " | ")}");
                    foreach (var (key, value) in quality.ints ?? new()) Log.Info($"SHARDTEXT {name} int {(uint)key} = {value}");
                    foreach (var (key, value) in quality.dids ?? new()) Log.Info($"SHARDTEXT {name} did {(uint)key} = 0x{value.id:X8}");
                    Log.Info($"SHARDTEXT {name} entity 0x{id.id:X8}");
                }
            }
            catch (Exception) { /* a record this server cannot read is left out */ }
        }
        Log.Info($"Shards in the data: {string.Join("; ", population.ShardDefinitions.Take(40).Select(s => $"{s.Name} 0x{s.Entity:X8} (visual 0x{s.Visual:X8}){(s.Words.Length > 0 ? ": " + s.Words[..Math.Min(90, s.Words.Length)].Replace('\n', ' ') : "")}"))}.");
        // Each vault's story shard at the far end of the place its glyph opens (0.4.60, VaultShards.cs).
        population.Shards = VaultShards.Place(population, Path.Combine(AppContext.BaseDirectory, "content", "shards.json"));
        // Lifestones Kingsland adds (the Arwic start's, 0.4.67; AddedLifestones.cs).
        AddedLifestones.Place(population, Path.Combine(AppContext.BaseDirectory, "content", "lifestones.json"));
        // Kingsland's small numbers (KingslandScale): every creature's and person's health a tenth of the game's own, once all are
        // placed (the captures' profiles, the fills, the wardens, the people). Their damage stays in the game's own units: a blow
        // is worked out there and scaled as it lands, like the players'.
        foreach (var actor in population.Actors.Values) { actor.Maximum = KingslandScale.Health(Math.Max(1, actor.Maximum), actor.Level); actor.Health = actor.Maximum; }
        var drudge = population.Actors.Values.Where(a => a.IsCreature && a.Name == "Drudge Outcast").MaxBy(a => a.Level);
        if (KingslandScale.Enabled)
            Log.Info($"Health on Kingsland's curve (KingslandScale: a tenth of the game's own at level 1, {KingslandScale.PerLevel:0.####}x a level after) for " +
                     $"every creature and person ({(drudge is null ? "" : $"a level {drudge.Level} Drudge Outcast has {drudge.Maximum}; ")}a level 1 character 10, " +
                     $"a level 10 one {KingslandScale.Health(PlayerProgression.ForNumber(10).Health, 10)}, a level 50 one {KingslandScale.Health(PlayerProgression.ForNumber(50).Health, 50)}).");
        else
            Log.Info($"Health and damage are the 2002 game's own (the curve is off: MODAC2_KINGSLAND_SCALE=1 turns it on): {(drudge is null ? "" : $"a level {drudge.Level} Drudge Outcast has {drudge.Maximum} health; ")}" +
                     $"a level 1 character {PlayerProgression.ForNumber(1).Health} health and {PlayerProgression.ForNumber(1).Vigor} vigor, a level 10 one {PlayerProgression.ForNumber(10).Health}.");
        // Each creature kind's body size, read now while the data file is open (build 236: a melee creature stands to fight at a
        // distance that suits it, CreatureAggression.StandOff).
        var bodies = population.Actors.Values.Where(a => a.IsCreature).Select(a => a.Visual).Distinct()
            .Select(v => population.Surfaces.BodyRadius(v)).ToList();
        if (bodies.Count > 0)
        {
            var stands = bodies.Select(CreatureAggression.StandOff).Order().ToList();
            Log.Info($"Creature bodies: {bodies.Count(b => b > 0)} of {bodies.Count} kinds' sizes read from their models; melee creatures stand " +
                     $"{stands[0]:0.0} to {stands[^1]:0.0} m from their prey (half of them within {stands[stands.Count / 2]:0.0} m; 3.5 m for all before build 236).");
        }
        // MODAC2_DIAG_HANDHELD=1: every hand-held definition (name, entity, implement, hands, who may use it), for choosing weapons.
        if (Environment.GetEnvironmentVariable("MODAC2_DIAG_HANDHELD") == "1")
            foreach (var t in population.ItemTemplates.Values.Where(t => (t.Mask & 0xC0) != 0).OrderBy(t => t.Name))
                Log.Info($"Handheld: {t.Name} | 0x{t.Entity:X8} | implement 0x{t.Implement:X} | mask 0x{t.Mask:X} | mode 0x{t.CombatMode:X} | by {(t.UsableBy.Length == 0 ? "anyone" : string.Join("/", t.UsableBy))}");
        // MODAC2_DIAG_ITEMS=1: every item definition (name, entity, slots, who may use it, the bodies its worn table names), for
        // choosing what a new character is given (the starting kit, 0.4.69).
        if (Environment.GetEnvironmentVariable("MODAC2_DIAG_ITEMS") == "1")
            foreach (var t in population.ItemTemplates.Values.OrderBy(t => t.Name))
                Log.Info($"Item: {t.Name} | 0x{t.Entity:X8} | icon 0x{t.Icon:X8} | mask 0x{t.Mask:X} | implement 0x{t.Implement:X} | by {(t.UsableBy.Length == 0 ? "anyone" : string.Join("/", t.UsableBy))} | worn {(t.Worn is { Count: > 0 } w ? Apparel.Wearers(w) + " [" + string.Join(",", w.Keys.Select(k => $"{k:X}")) + "]" : "-")}");
        return population;
    }

    /// <summary>A name from the data without the game's grammar marker: "Test Storekeeper[e]" is "Test Storekeeper".</summary>
    internal static string PlainTitle(string text)
    {
        var bracket = text.IndexOf('[');
        return (bracket > 0 ? text[..bracket] : text).Trim();
    }

    /// <summary>Kingsland's price for a shelf of a Legions store group, by the group's name (the data has none).</summary>
    internal static double StorePrice(string title) => title switch
    {
        "Butchered Traits" or "Mined Traits" => 5,
        "Refined Traits" => 15,
        "Creature Trophies" => 20,
        "Harvesting Tools" or "Crafting Tools" => 30,
        _ => 60,
    };

    /// <summary>
    /// One installed item definition (a quest's ingredient, such as Shear Beetle Flesh) as an item template, so a corpse can hold it and a pack show it
    /// as the game's own (QuestPlaces.cs "items"); null when the installed data cannot give one the game draws.
    /// </summary>
    internal SavedItem? InstalledItem(DatReader portal, uint entity, Func<StringInfo?, string> resolve) =>
        ItemTemplates.TryGetValue(entity, out var known) ? known : CraftItem(portal, entity, resolve);

    /// <summary>The crafting materials the game's own table of craft traits names, by entity (CraftCatalog.ReadTraits).</summary>
    internal Dictionary<uint, uint> MaterialTraits { get; } = new();

    private SavedItem? CraftItem(DatReader portal, uint entity, Func<StringInfo?, string> resolve)
    {
        if (entity >> 24 != 0x47 || !portal.contains(new DataId(entity)) || !portal.contains(new DataId(0x81000000 | (entity & 0xFFFFFF)))) return null;
        try
        {
            using var reader = portal.getFileReader(new DataId(0x81000000 | (entity & 0xFFFFFF)));
            var quality = new CBaseQualities(reader);
            uint Stat(uint key, uint fallback = 0) => quality.ints?.TryGetValue((IntStat)key, out var v) == true && v >= 0 ? (uint)v : fallback;
            // 0x400081: the Legions data's survey maps, 0xB0081 its ataur saddles: made at the Craft tab (Surveying, Quest Recipes; 10 December 2026, "restore all of it").
            if (Stat(0x14) is not (0x81 or 0x10081 or 0x20081 or 0x30081 or 0x40081 or 0x80081 or 0xC0081 or 0xE0081 or 0x200081 or 0x400081 or 0xB0081)) return null;
            if (!ItemTemplates.TryGetValue(entity, out var item))
            {
                var visual = OwnVisual(portal, quality); var icon = quality.weenieDesc?.iconDid.id ?? 0;
                if (visual == 0 || icon == 0 || !portal.contains(new DataId(visual)) || !portal.contains(new DataId(icon))) return null;
                item = new SavedItem { Entity = entity, Visual = visual, Name = resolve(quality.weenieDesc?.name), NativeName = quality.weenieDesc?.name,
                    Icon = icon, Mask = Stat(0x113), Hand = Stat(0x114, 1), Implement = Stat(4000), CombatMode = Stat(602),
                    Preferred = Stat(0x11A), Secondary = Stat(0x115), Precluded = Stat(283), Worn = WornTable(portal, entity),
                    UsableBy = ItemSpecies.UsableBy(DescriptionOf(quality, resolve)) };
                if (item.Name.Length == 0 || item.Name.Contains("{{")) return null;
                ItemTemplates[entity] = item;
            }
            item.CraftTrait = Stat(800); item.CraftTraitAmount = Stat(801);
            // The Legions data's materials: their trait is in the game's table of craft traits, not in their own qualities.
            if (item.CraftTrait == 0 && MaterialTraits.TryGetValue(entity, out var trait)) { item.CraftTrait = trait; item.CraftTraitAmount = 1; }
            item.Requirements = EquipmentRequirements.Read(quality);
            return item;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Clothing, armour and jewelry the installed data defines, by entity (see <see cref="LoadWearables"/>).</summary>
    public Dictionary<uint, SavedItem> Wearables { get; } = new();

    /// <summary>
    /// The model an object is drawn with by its own installed records: its physics object (stat 1, PhysObj), either a
    /// visual itself or a physics entity (an EntityDesc: <c>[flags]</c>, then by flag 0x1 its id, 0x2 its type, 0x4 a
    /// runtime id of two words and 0x8 the data id, here the visual; AC2RE's EntityDesc reader). 0 when there is none the
    /// data has.
    /// </summary>
    internal static uint OwnVisual(DatReader portal, CBaseQualities quality)
    {
        if (quality.dids?.TryGetValue((DataIdStat)1, out var physics) != true || !portal.contains(physics)) return 0;
        var visual = 0u;
        if (physics.id >> 24 == 0x1F) visual = physics.id;
        else if (physics.id >> 24 == 0x47)
        {
            var words = portal.readFileBytes(physics);
            var at = 0;
            uint Word() { var value = at + 4 <= words.Length ? BitConverter.ToUInt32(words, at) : 0; at += 4; return value; }
            var flags = Word();
            var id = (flags & 1) != 0 ? Word() : physics.id;
            if ((flags & 2) != 0) Word();
            if ((flags & 4) != 0) { Word(); Word(); }
            if ((flags & 8) != 0 && id == physics.id) visual = Word();
        }
        return visual >> 24 == 0x1F && portal.contains(new DataId(visual)) ? visual : 0;
    }

    /// <summary>An item's worn-appearance table from its weenie state (record 0x71 plus the entity's low 24 bits), or null.</summary>
    internal static Dictionary<uint, uint>? WornTable(DatReader portal, uint entity)
    {
        var state = new DataId(0x71000000 | (entity & 0xFFFFFF));
        if (!portal.contains(state)) return null;
        try { return Apparel.ReadWornTable(portal.readFileBytes(state), state.id); }
        catch (Exception) { return null; }
    }

    /// <summary>An item's own description text (string stat 258), or "".</summary>
    private static string DescriptionOf(CBaseQualities quality, Func<StringInfo?, string> resolve) =>
        quality.stringInfos?.TryGetValue((StringInfoStat)258, out var described) == true ? resolve(described) : "";

    /// <summary>
    /// Every item the installed data lets a character wear outside the hands (stat 275 names a body or jewelry slot), as an
    /// item template: its name, icon, slots, precluded slots and worn table from its own records, and the model it is drawn
    /// with from its physics object (stat 1, PhysObj: a physics entity [flags 0x0B][id][type][visual] or a visual itself).
    /// Loot already gave some of these a template; those keep it.
    /// </summary>
    private static void LoadWearables(WorldPopulation population, DatReader portal, Func<StringInfo?, string> resolve)
    {
        foreach (var did in portal.dids.Where(d => d.id >> 24 == 0x81).ToList())
        {
            var entity = 0x47000000 | (did.id & 0xFFFFFF);
            if (!portal.contains(new DataId(entity))) continue;
            try
            {
                using var reader = new AC2Reader(new MemoryStream(portal.readFileBytes(did)));
                var quality = new CBaseQualities(reader);
                uint Stat(uint key, uint fallback) => quality.ints?.TryGetValue((IntStat)key, out var value) == true && value >= 0 ? (uint)value : fallback;
                var mask = Stat(275, 0);
                if ((mask & Apparel.AllSlots & ~Apparel.HandSlots) == 0) continue;
                if (population.ItemTemplates.TryGetValue(entity, out var known)) { population.Wearables[entity] = known; continue; }
                var visual = OwnVisual(portal, quality);
                if (visual == 0) continue;
                var name = resolve(quality.weenieDesc?.name);
                var item = new SavedItem {
                    Entity = entity, Visual = visual, Name = string.IsNullOrWhiteSpace(name) ? "Item" : name,
                    NativeName = quality.weenieDesc?.name, Icon = quality.weenieDesc?.iconDid.id ?? 0,
                    Mask = mask, Hand = Stat(276, 1), Preferred = Stat(282, 0), Secondary = Stat(277, 0),
                    Precluded = Stat(283, 0), Worn = WornTable(portal, entity)
                };
                population.ItemTemplates[entity] = item;
                population.Wearables[entity] = item;
            }
            catch (Exception) { /* An item whose installed records cannot be read is not offered. */ }
        }
    }

    private static SavedItem? LoadDevelopmentPotion(DatReader portal)
    {
        const uint definition = 0x47001745, visual = 0x1F000E3F, physical = 0x47001773;
        const uint icon = 0x20000268, qualities = 0x81001745;
        try
        {
            if (!portal.contains(new DataId(definition)) || !portal.contains(new DataId(visual)) ||
                !portal.contains(new DataId(physical)) || !portal.contains(new DataId(icon)) ||
                !portal.contains(new DataId(qualities))) return null;
            var descriptor = portal.readFileBytes(new DataId(qualities));
            if (descriptor.Length != 288 || Fingerprint(descriptor) != 0xEFFEB5EC9E8B026AUL) return null;
            using var expectedStream = new MemoryStream();
            using (var writer = new BinaryWriter(expectedStream, System.Text.Encoding.UTF8, leaveOpen: true))
                foreach (var value in new uint[] { 0x0B, physical, 0x40000001, visual }) writer.Write(value);
            if (!portal.readFileBytes(new DataId(physical)).AsSpan().SequenceEqual(expectedStream.ToArray())) return null;
            return new SavedItem { Entity = definition, Visual = visual, Name = "Health Potion", Mask = 0 };
        }
        catch (Exception) { return null; }
    }

    private static ulong Fingerprint(byte[] bytes)
    {
        var hash = 0xcbf29ce484222325UL;
        foreach (var value in bytes) hash = unchecked((hash ^ value) * 0x100000001b3UL);
        return hash;
    }

    /// <summary>Places an actor made while the server runs (a world event's), so scenes show it like any other.</summary>
    public void Add(WorldActor actor)
    {
        Actors[actor.Id] = actor;
        var block = actor.At.Cell >> 16;
        if (!_blocks.TryGetValue(block, out var list)) _blocks[block] = list = new();
        list.Add(actor);
    }

    /// <summary>Takes an actor out of the world (its scenes drop it at their next refresh).</summary>
    public void Remove(ulong id)
    {
        if (!Actors.Remove(id, out var actor)) return;
        foreach (var list in _blocks.Values) list.Remove(actor);
    }

    /// <summary>
    /// Actors within <paramref name="radius"/>. With <paramref name="sight"/> it measures what a player can see
    /// (<see cref="SightDistance"/>: a building's rooms and the street outside see each other), else the distance creatures and
    /// NPCs use (<see cref="Distance"/>).
    /// </summary>
    public IEnumerable<WorldActor> Near(Placement at, float radius = 180, bool sight = false)
    {
        var bx = (int)(at.Cell >> 24); var by = (int)((at.Cell >> 16) & 255);
        for (var x = Math.Max(0, bx - 2); x <= Math.Min(255, bx + 2); x++)
            for (var y = Math.Max(0, by - 2); y <= Math.Min(255, by + 2); y++)
                if (_blocks.TryGetValue((uint)(x << 8 | y), out var actors))
                    foreach (var actor in actors)
                        if ((sight ? SightDistance(at, actor.At) : Distance(at, actor.At)) <= radius) yield return actor;
    }

    /// <summary>
    /// The landblocks whose indoor cells are dungeon rooms, cut off from any outdoors: the dungeons with portals, and landblocks
    /// where something is placed indoors and nothing outdoors. In every other landblock the indoor cells are a building's rooms.
    /// </summary>
    internal static HashSet<uint> DungeonLandblocks { get; private set; } = new();
    internal static HashSet<uint> SurfaceRooms { get; private set; } = new();

    /// <summary>
    /// How far apart two places are for what a player sees and who sees whom. Like <see cref="Distance"/>, except that a
    /// building's rooms (indoor cells of a landblock that is not a dungeon) share their landblock's frame with the outdoors, so
    /// stepping into a building no longer makes every creature, NPC and player outside vanish, nor hides the people inside.
    /// Creatures' senses keep <see cref="Distance"/>: they do not notice anyone through a wall.
    /// </summary>
    internal static float SightDistance(Placement from, Placement to)
    {
        var distance = Distance(from, to);
        if (!float.IsPositiveInfinity(distance)) return distance;
        if (OutdoorGrid.IsIndoor(from.Cell) && !SurfaceRooms.Contains(from.Cell) && DungeonLandblocks.Contains(from.Cell >> 16) ||
            OutdoorGrid.IsIndoor(to.Cell) && !SurfaceRooms.Contains(to.Cell) && DungeonLandblocks.Contains(to.Cell >> 16)) return distance;
        return FrameDistance(from, to);
    }

    /// <summary>How far apart two places are in the landblocks' frame, whatever walls or dungeons lie between.</summary>
    internal static float FrameDistance(Placement from, Placement to)
    {
        var x = to.X - from.X + ((int)(to.Cell >> 24) - (int)(from.Cell >> 24)) * 160;
        var y = to.Y - from.Y + ((int)((to.Cell >> 16) & 255) - (int)((from.Cell >> 16) & 255)) * 160;
        var z = to.Z - from.Z;
        return MathF.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>How far apart two places are over the ground (the landblocks' frame, heights left out).</summary>
    internal static float GroundDistance(Placement from, Placement to) => FrameDistance(from, to with { Z = from.Z });

    internal static float Distance(Placement from, Placement to)
    {
        var a = from.Cell & 65535; var b = to.Cell & 65535;
        var outdoors = a is > 0 and <= 64 && b is > 0 and <= 64;
        // The rooms of one dungeon share their landblock's frame; other places that are not both outdoors cannot be compared.
        if (!outdoors && from.Cell != to.Cell && !DungeonCells.SameDungeon(from.Cell, to.Cell)) return float.PositiveInfinity;
        var x = to.X - from.X; var y = to.Y - from.Y;
        if (outdoors) {
            x += ((int)(to.Cell >> 24) - (int)(from.Cell >> 24)) * 160;
            y += ((int)((to.Cell >> 16) & 255) - (int)((from.Cell >> 16) & 255)) * 160;
        }
        var z = to.Z - from.Z;
        return MathF.Sqrt(x * x + y * y + z * z);
    }
}

/// <summary>
/// A quest from a person (a "hunt" since 0.4.20). <see cref="Kind"/>: Kill = defeat <see cref="Goal"/> of the
/// <see cref="Targets"/>; Collect = bring <see cref="Goal"/> of the quest item <see cref="Item"/>, which a target's corpse holds
/// for whoever has the quest (<see cref="Chance"/> a kill); Warden = defeat the warden of the dungeon <see cref="Dungeon"/>.
/// <see cref="RewardItem"/>: an item definition given with the experience. <see cref="Chapter"/>: offered from that storyline
/// chapter on (a storyline quest). <see cref="Kingdom"/>: only for members of that kingdom, or of any with "any".
/// </summary>
internal sealed record HuntQuest(uint Id, uint Npc, string Title, string Text, uint Goal, uint Level,
    uint Prerequisite, uint LimitSeconds, uint RepeatSeconds, uint XpBasisPoints, uint XpCap, uint[] Targets,
    QuestGoal Kind = QuestGoal.Kill, string Item = "", double Chance = 1, string Dungeon = "", uint RewardItem = 0,
    int Chapter = 0, string Kingdom = "", string RewardName = "", string RewardText = "", int RewardArmour = -1, int RewardXpBonus = 0, bool Once = false,
    uint Receiver = 0, string ReceiverName = "", bool RequireCompleted = false)
{
    public ulong CraftGiver { get; init; }
    public bool From(WorldActor actor) => actor.IsNpc && (CraftGiver != 0 ? actor.Id == CraftGiver :
        !actor.CraftPerson && WorldPopulation.NpcIdentity(actor) == Npc);
    /// <summary>An escort's destination (0.4.52, <see cref="QuestGoal.Escort"/>): the giver walks with the player to it.</summary>
    public Placement? Destination { get; init; }
    public string DestinationName { get; init; } = "";
    /// <summary>How near the destination the giver must come for the escort to be done.</summary>
    public float Radius { get; init; } = 8;
    /// <summary>
    /// A story quest's parts (<see cref="QuestGoal.Story"/>, 0.4.75): the quests whose hand-in, after the story was taken, counts
    /// toward it (RestoredQuestGameplay.cs).
    /// </summary>
    public uint[] Parts { get; init; } = [];
    public VaultGlyphs.Vault[] RewardGlyphs { get; init; } = [];
    /// <summary>
    /// A collect quest's item as the 2002 data has it (2 December 2026, your "restore quest Cauldron of Tanacha"): the installed item's entity
    /// (Shear Beetle Flesh 0x47000F79), so what a corpse holds and the pack shows is the game's own item, not a token with a name.
    /// </summary>
    public uint ItemEntity { get; init; }
    /// <summary>A reward that is one of content/consumables.json's items by name (the Broth of Tanacha), given on the hand-in.</summary>
    public string RewardConsumable { get; init; } = "";
}

/// <summary>Escort (0.4.52): the giver walks with the player to a place (EscortGameplay.cs). Story (0.4.75): done when its
/// <see cref="HuntQuest.Parts"/> are (RestoredQuestGameplay.cs).</summary>
internal enum QuestGoal { Kill, Collect, Warden, Vault, Delivery, Escort, Story }

internal sealed record ObservedLootBundle(uint Weight, SavedItem[] Items);
internal sealed record StoreOffer(uint Definition, double Price, string Name, uint Remaining = uint.MaxValue);
