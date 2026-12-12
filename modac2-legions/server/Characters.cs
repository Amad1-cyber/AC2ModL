using System.Text.Json;
using AC2RE.Definitions;

namespace MODAC2.Server;

internal sealed class SavedCharacter
{
    public ulong Id { get; set; }
    public string Account { get; set; } = "";
    public string Name { get; set; } = "";
    public uint EntityDid { get; set; }
    public uint StartArea { get; set; }
    public SpeciesType Species { get; set; }
    public SexType Sex { get; set; }
    public ClassType Class { get; set; }
    public uint Implement { get; set; }

    /// <summary>Character creation sliders, keyed by PhysiqueType.</summary>
    public Dictionary<uint, float> Physique { get; set; } = new();

    /// <summary>Where the character was last seen; null until it first moves.</summary>
    public Placement? Position { get; set; }

    /// <summary>Counts world entries; the client uses it to tell one avatar lifetime from the next.</summary>
    public ushort Instance { get; set; }
    /// <summary>Health and vigor now, in Kingsland's units since 0.4.59 (<see cref="KingslandScale"/>: 10 and 25 at level 1).</summary>
    public uint Health { get; set; } = KingslandScale.Enabled ? 10u : 100u; // (0.4.93: the 2002 level 1, 100 and 100, unless the curve is on)
    public uint Vigor { get; set; } = KingslandScale.Enabled ? 25u : 100u;
    /// <summary>The level's maximum health and vigor in the game's own units (its level table: 100 and 100 at level 1), before
    /// vitae. The game is told them in Kingsland's (<see cref="RawHealth"/>, <see cref="RawVigor"/>).</summary>
    public uint MaxHealth { get; set; } = 100;
    public uint MaxVigor { get; set; } = 100;

    /// <summary>Which units <see cref="Health"/> and <see cref="Vigor"/> are saved in: 0 the game's own (before 0.4.59), 1
    /// Kingsland's (<see cref="KingslandScale.Convert"/> brings an older character over at its next entry).</summary>
    public int VitalsScale { get; set; }

    /// <summary>Vitae points lost to deaths and not yet earned back (0 = full vitae); see <see cref="MODAC2.Server.Vitae"/>.</summary>
    public uint VitaePenalty { get; set; }

    /// <summary>Experience earned towards winning back the next vitae point.</summary>
    public ulong VitaeProgress { get; set; }

    /// <summary>GM mode in force for this stay (GameMasterGameplay.cs): an admin account's character on a checked connection,
    /// unless switched off with <c>@gm off</c>. Decided at every world entry, so it is not saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool GameMaster { get; set; }
    /// <summary>The admin switched GM mode off for this character (<c>@gm off</c>); saved, so it stays off until <c>@gm on</c>.</summary>
    public bool GameMasterOff { get; set; }
    /// <summary>The level's maximum health in the game's own units, times <see cref="GameMasterRules.HealthFactor"/> in GM mode.</summary>
    [System.Text.Json.Serialization.JsonIgnore] private uint LevelHealth => GameMaster ? MaxHealth * GameMasterRules.HealthFactor : MaxHealth;
    /// <summary>The level's maximum health and vigor as the game is told them (its "raw level" stats 0x100 and 0x101), in
    /// Kingsland's units: a tenth and a quarter of the level table's (so vitae, the share 0x107 shows of it, reads the same).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public uint RawHealth => WithStart(KingslandScale.Health(LevelHealth, Level), HealthStartOffset);
    [System.Text.Json.Serialization.JsonIgnore] public uint RawVigor => WithStart(KingslandScale.Vigor(MaxVigor), VigorStartOffset);

    /// <summary>The maximum health and vigor this character was made with, in Kingsland's units at level 1 (0.4.69: 5 to 20 each,
    /// at random, StartingRoll); 0 for a character made before, which has the level table's 10 and 25. Every level after keeps
    /// the difference from the table's own start.</summary>
    /// <summary>The Examine panel's text colour chosen with @examinestyle (0: the default, white; ExaminationReply.Styles). Saved
    /// under a new name in 0.4.77: the old ExamineStyle choices named colours they did not show, so they are left behind.</summary>
    public uint ExamineColour { get; set; }
    public uint StartHealth { get; set; }
    public uint StartVigor { get; set; }
    /// <summary>The one weapon this character was made to start with (StartingRoll.Weapon), given at its first entry; null for a
    /// character made before 0.4.69, which starts with one of each kind.</summary>
    public string? StartWeapon { get; set; }
    // (The rolled start is in Kingsland's units: with the curve off, as in 2002, the level table's own 100 and 100 stand and nothing is added.)
    [System.Text.Json.Serialization.JsonIgnore] private int HealthStartOffset =>
        (StartHealth == 0 || !KingslandScale.Enabled ? 0 : (int)StartHealth - (int)KingslandScale.Health(PlayerProgression.ForNumber(1).Health, 1)) + CharacterAttributes.HealthBonus(Attributes);
    [System.Text.Json.Serialization.JsonIgnore] private int VigorStartOffset =>
        (StartVigor == 0 || !KingslandScale.Enabled ? 0 : (int)StartVigor - (int)KingslandScale.Vigor(PlayerProgression.ForNumber(1).Vigor)) + CharacterAttributes.VigorBonus(Attributes);
    /// <summary>Kingsland's eight attributes (CharacterAttributes, 0.4.69), each 1 at the start, and the level up to which their
    /// points (5 a level) have been given.</summary>
    public Dictionary<string, uint> Attributes { get; set; } = new();
    public uint AttributesUpTo { get; set; }
    private static uint WithStart(uint scaled, int offset) => (uint)Math.Max(1, (long)scaled + offset);

    /// <summary>The maximum health and vigor after vitae (the game's "cached maximum" stats 0x107 and 0x108): what health
    /// and vigor can actually reach. Worked out in the game's own units (vitae, the skills' effects) and then scaled.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<ActiveEffect> Effects { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public uint ProfessionMastery { get; set; }
    /// <summary>The worn looks (appearance records) the body has been drawn with since the server started (Appearance.VisualDesc):
    /// one no longer worn is sent as not worn, so no game keeps drawing it (1.0.0 build 206). The records only the Remastery copies
    /// have (the crown's, the armoury's headpieces') are kept apart, for the games that have them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> ShownLooks { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<uint> ShownRemasteryLooks { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public uint HealthCap =>
        WithStart(Math.Max(1, KingslandScale.Health((uint)Math.Max(0, SkillEffect.Modify(Effects, 0x40107, MODAC2.Server.Vitae.Cap(LevelHealth, VitaePenalty))), Level)), HealthStartOffset);
    [System.Text.Json.Serialization.JsonIgnore] public uint VigorCap =>
        WithStart(Math.Max(1, KingslandScale.Vigor((uint)Math.Max(0, SkillEffect.Modify(Effects, 0x40108, MODAC2.Server.Vitae.Cap(MaxVigor, VitaePenalty))))), VigorStartOffset);

    public uint Level { get; set; } = 1;
    public uint Gold { get; set; }
    public ulong Experience { get; set; }
    /// <summary>The game's own option flags as the player last set them in its Options (its settings upload 0x8212000C), sent back
    /// at each login; null until the game first uploads them (Script2002.DefaultGameOptions: damage numbers shown).</summary>
    public uint? GameOptions { get; set; }
    /// <summary>1 once the game has uploaded its options since 0.4.74, which turned on accepting trades, fellowships and allegiances
    /// for everyone (Script2002.AcceptOptions); before that they are sent on whatever the saved options say.</summary>
    public uint OptionsVersion { get; set; }
    /// <summary>Whether this character has had its Beginner's Manual (the kit's, or the one given once since 0.4.75).</summary>
    public bool ManualGiven { get; set; }
    /// <summary>The character was given its Salvaging Kit (SalvageGameplay.cs, 1.0.4); a lost one comes back with @salvage.</summary>
    public bool SalvageKitGiven { get; set; }
    /// <summary>Experience earned in each crafting and gathering vocation, independent of combat experience.</summary>
    public Dictionary<string, uint> VocationXp { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public ulong CraftExperience => VocationXp.Values.Aggregate(0UL, (total, amount) => total + amount);
    public ulong AvailableExperience { get; set; }
    public uint SkillCredits { get; set; }
    /// <summary>Trained skills and their ranks.</summary>
    public Dictionary<uint, uint> Skills { get; set; } = new();

    /// <summary>
    /// The experience spent on each raised skill. A skill missing here (a character saved before skills could be
    /// raised) has spent exactly what its rank costs.
    /// </summary>
    public Dictionary<uint, ulong> SkillExperience { get; set; } = new();

    /// <summary>The skill being untrained, or 0. Experience earned meanwhile is paid back from the skill's spent experience.</summary>
    public uint UntrainingSkill { get; set; }
    public Dictionary<uint, DateTimeOffset> SkillCooldowns { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public bool SkillDisplayNeedsRefresh { get; set; }
    public Dictionary<uint, ActiveHunt> ActiveHunts { get; set; } = new();
    public Dictionary<uint, SavedQuestJournal> QuestJournal { get; set; } = new();
    public Dictionary<uint, DateTimeOffset> HuntCompletions { get; set; } = new();
    public Placement? Binding { get; set; }

    /// <summary>
    /// The quickslot bar, by slot: what the game last told the server with SetShortcut. Until the player changes anything
    /// (<see cref="HotbarCustomized"/>) the bar shows the species' three basic attacks in its first slots.
    /// </summary>
    public Dictionary<uint, SavedShortcut> Hotbar { get; set; } = new();
    public bool HotbarCustomized { get; set; }
    /// <summary>@windows off (build 200): quest offers, quest rewards and signs only in chat, not also in the game's own message window.</summary>
    public bool NoMessageWindows { get; set; }

    public List<SavedItem> Items { get; set; } = new();
    /// <summary>Items this character put on the ground. Kept in the same atomic save as inventory so a restart cannot duplicate a drop.</summary>
    public List<SavedGroundItem> GroundItems { get; set; } = new();
    /// <summary>Recoverable worn equipment, saved atomically with inventory.</summary>
    public List<SavedDeathCorpse> DeathCorpses { get; set; } = new();
    public Dictionary<uint, uint> CraftProgress { get; set; } = new();
    public HashSet<uint> KnownRecipes { get; set; } = new();
    public DateTimeOffset CraftReadyAt { get; set; }
    /// <summary>
    /// The Legions craft skills (NativeCraft.cs, build 227), by skill data ID: each one's level, the craft experience it holds toward its
    /// next level, and what it earned since <see cref="CraftLearningResetAt"/> (its learning rate falls as that grows). A skill not here is level 0.
    /// </summary>
    public Dictionary<uint, SavedCraftSkill> CraftSkills { get; set; } = new();
    /// <summary>All craft experience ever earned (the game's TotalCraftXP, 64-bit stat 1000).</summary>
    public ulong TotalCraftExperience { get; set; }
    /// <summary>The free pool (AvailableCraftXP, 64-bit stat 1001): a fifth of all craft experience, spent by the Craft tab's raise on any skill.</summary>
    public ulong AvailableCraftExperience { get; set; }
    /// <summary>When the day's craft learning starts over: 22 hours after the first craft experience earned since the last time.</summary>
    public DateTimeOffset CraftLearningResetAt { get; set; }
    public ulong NextItemSequence { get; set; }
    public bool StarterGearGranted { get; set; }
    public bool StarterPotionGranted { get; set; }
    /// <summary>The characters on this one's friends list, by name (FriendsGameplay).</summary>
    public List<string> Friends { get; set; } = new();
    /// <summary>Those on <see cref="Friends"/> marked as family (0.4.70, @family): every name here is on the friends list too.</summary>
    public List<string> Family { get; set; } = new();

    /// <summary>The kingdom pledged to at one of its stones ("Order of Dereth", "Shadow", "Dominion"), or "".</summary>
    public string Kingdom { get; set; } = "";

    /// <summary>Kingdom Points earned with each kingdom (0.4.75, KingdomGameplay.cs): kept apart, so a return finds its own again.</summary>
    public Dictionary<string, uint> KingdomPoints { get; set; } = new();

    /// <summary>The character this one swore allegiance to (0: none).</summary>
    public ulong Patron { get; set; }

    /// <summary>Experience credited to the patron while the current oath has been in effect.</summary>
    public ulong AllegianceExperiencePassed { get; set; }

    /// <summary>
    /// The game's window and HUD layout (UISaveLocations, native 0x6F), as it last uploaded it (0x8212000E): by layout, by window,
    /// five words each (four position values and whether it is open). Sent back at login in the options profile (bit 0x10).
    /// </summary>
    public Dictionary<uint, Dictionary<uint, uint[]>> UiLayout { get; set; } = new();

    /// <summary>The character turned the game's Compass (its radar, top right) off with <c>@compass off</c>: it is then returned
    /// closed at each login instead of open (<see cref="MODAC2.Server.UiLayout.CompassWindow"/>).</summary>
    public bool CompassOff { get; set; }

    /// <summary>The places the character teleported to, the latest first (TeleportGameplay: <c>@tp</c> lists them, the host's
    /// Teleport window shows them below where to go).</summary>
    public List<SavedPlace> TeleportPlaces { get; set; } = new();

    /// <summary>The vaults' story shards whose vision the character has seen (VaultShardGameplay: the first one rewards).</summary>
    public List<string> ShardsSeen { get; set; } = new();

    /// <summary>The attack techniques once put on the quickslot bar for the character (QuickslotGameplay: one the player took off
    /// stays off).</summary>
    public List<uint> QuickslotsOffered { get; set; } = new();

    /// <summary>The Story scenes the character has earned (a vault shard's: VaultShardGameplay), sent in the act registry of every
    /// session start and listed on the Quest panel's Story page, their circles checked.</summary>
    public List<uint> StoryScenes { get; set; } = new();
}

/// <summary>A place teleported to: what <c>@tp</c> takes to go there again, how it is shown, and the named place nearest it.</summary>
internal sealed class SavedPlace
{
    public string To { get; set; } = "";
    public string Label { get; set; } = "";
    public string Near { get; set; } = "";
    public DateTimeOffset When { get; set; }
}

internal sealed class SavedGroundItem
{
    public SavedItem Item { get; set; } = new();
    public Placement Position { get; set; } = null!;
    public ushort Instance { get; set; } = 1;
}

/// <summary>One quickslot: a skill (0x40000001), an item (0x40000002) or an enumeration entry (0x40000004) and its id.</summary>
internal sealed class SavedShortcut
{
    public const uint Skill = 0x40000001, Item = 0x40000002, Enumeration = 0x40000004;
    public uint Kind { get; set; }
    public ulong Value { get; set; }
}

internal sealed class ActiveHunt
{
    public uint Kills { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>How far a quest of several steps has come, for those that keep it (the Old Cragstone Excavation: CragstoneExcavation.cs).</summary>
    public uint Stage { get; set; }
}

/// <summary>One Legions craft skill of a character (the game's CraftSkillRecord): see <see cref="NativeCraft"/>.</summary>
internal sealed class SavedCraftSkill
{
    public uint Level { get; set; }
    /// <summary>Craft experience put toward the next level (the record's m_uliAvailableCraftXP).</summary>
    public ulong Experience { get; set; }
    /// <summary>Craft experience earned in this skill since the day's learning last started over (m_uliXPEarnedToday).</summary>
    public ulong EarnedToday { get; set; }
}

internal sealed class SavedItem
{
    public ulong Id { get; set; }
    public uint Entity { get; set; }
    public uint Visual { get; set; }
    public uint Implement { get; set; }
    public uint Mask { get; set; } = 0x40;
    public uint Hand { get; set; } = 1;
    public uint Equipped { get; set; }
    public uint CombatMode { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public uint ShieldCombatMode { get; set; }
    /// <summary>A readable name for chat and examination. Saved with the character.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The quest this item is gathered for (a quest item: the quest's id), else 0. Quest items are Kingsland's own: drawn with the
    /// vault glyphs' model, named for what they are, taken by the quest's giver when the quest is handed in.
    /// </summary>
    public uint Quest { get; set; }
    public uint Quantity { get; set; } = 1;
    public uint CraftedRecipe { get; set; }
    public string CraftedBy { get; set; } = "";
    public int CraftQuality { get; set; }
    public uint MaterialQuality { get; set; }
    public uint MaterialPurity { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public uint MaterialRating => CraftTraitAmount + Math.Min(MaterialQuality, 3) + Math.Min(MaterialPurity, 30);
    public Dictionary<uint, float>? CraftColours { get; set; }
    public Dictionary<uint, CraftItemBonus>? CraftBonuses { get; set; }

    public float CraftBonus(uint stat) => CraftBonuses?.GetValueOrDefault(stat)?.Current is { } bonus &&
        float.IsFinite(bonus.Magnitude) ? Math.Clamp(bonus.Magnitude, 0, 100) : 0;

    /// <summary>A retail treasure property the item carries (<see cref="RetailItemProperties"/>, 0.5.3): from treasure of a grade, or a 2002 recipe's mutation.</summary>
    public ItemProperty? Property { get; set; }

    /// <summary>The percent the item's retail property adds to a stat (none for another stat, at most 15).</summary>
    public float PropertyBonus(uint stat) => Property is { } property && property.Stat == stat && float.IsFinite(property.Percent)
        ? Math.Clamp(property.Percent, 0, 15) : 0;

    /// <summary>What the item adds to a stat in combat, in percent: its timed craft bonus and its retail property.</summary>
    public float ItemBonus(uint stat) => CraftBonus(stat) + PropertyBonus(stat);

    public void CopyCraftStateFrom(SavedItem item)
    {
        MaterialQuality = item.MaterialQuality;
        if (MaterialQuality != 0) NativeName = null;
        MaterialPurity = item.MaterialPurity;
        CraftColours = item.CraftColours is { } colours ? new(colours) : null;
        CraftBonuses = item.CraftBonuses is { } bonuses ? new(bonuses) : null;
        Property = item.Property;
    }
    /// <summary>Kingsland treasure's grade, 0 to 7 (<see cref="TreasureCatalog"/>): +1 weapon damage or armour each, named in the item's name.</summary>
    public int LootGrade { get; set; }
    /// <summary>What the item adds to weapon damage (held) or armour (worn, or a shield): its crafted quality, its treasure grade
    /// and, for one of the armoury's metal swords and shields (0.4.77), its metal (copper +2 to gold +6).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Bonus => GradeBonus + MaterialBonus;
    /// <summary>The crafted quality and treasure grade alone (what salvage gives back).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int GradeBonus => Math.Clamp(CraftQuality, 0, 3) + Math.Clamp(LootGrade, 0, TreasureCatalog.MaximumGrade);
    [System.Text.Json.Serialization.JsonIgnore]
    public int MaterialBonus => GameServer.ArmouryOf(this)?.MaterialBonus ?? 0;

    /// <summary>
    /// An authored item (a quest's own reward, such as Mijeeko's Hollow Crown, 0.4.39): its literal name stays (never the base
    /// definition's), its own words show when examined, its armour replaces Kingsland's name rule when not negative, and while
    /// worn it adds <see cref="ExperienceBonus"/> percent to all experience earned.
    /// </summary>
    public bool Authored { get; set; }
    /// <summary>
    /// Attuned (bonded) to its owner (0.4.53, your "the first 3 weapons and the Hollow Crown attuned, bonded"): the starting
    /// weapons and the Hollow Crown. It stays worn when its owner dies (no corpse takes it) and cannot be given away.
    /// </summary>
    public bool Bonded { get; set; }
    public string Text { get; set; } = "";
    public int ArmourOverride { get; set; } = -1;
    /// <summary>A weapon's own damage, the same at every level (0 and 0: by its kind and the striker's level, Weapons.cs): a new
    /// character's starting weapon does 1 to 2 (0.4.69, your "a random weapon from unholy/holy weapons 1 to 2 damage").</summary>
    public uint DamageLow { get; set; }
    public uint DamageHigh { get; set; }
    /// <summary>A head or body part (0.4.73, BodyPartsGameplay.cs): the level of the creature it came from (0: not one), and for a
    /// head the experience a townsperson who gives hunts pays for it.</summary>
    public uint PartLevel { get; set; }
    public uint BountyXp { get; set; }
    public int ExperienceBonus { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public uint CraftTrait { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public uint CraftTraitAmount { get; set; }

    /// <summary>
    /// The item's own name string from the game data, variables included, so the client can build the real name.
    /// Not saved: it is filled in from the item's definition whenever the item is sent.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AC2RE.Definitions.StringInfo? NativeName { get; set; }

    /// <summary>
    /// The item's icon: the data id its installed definition names (the weenie description's IconID). The game draws the
    /// pack icon from it; without it the pack shows an hourglass. Not saved: it is filled in whenever the item is sent.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public uint Icon { get; set; }

    /// <summary>
    /// The item's hand profile from its installed definition: where it may be worn (<see cref="Mask"/>, stat 0x113), the
    /// slot it prefers (0x11A) and the holding locations it is parented to (<see cref="Hand"/>, 0x114, and 0x115). The
    /// game's equip acknowledgement carries them. Not saved: filled in from the definition whenever items are sent.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public uint Preferred { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public uint Secondary { get; set; }

    /// <summary>
    /// For clothing and armour, how the item looks on each body: species-sex key (<see cref="Apparel.Key"/>) to the
    /// appearance record shown as worn. A body it does not name cannot wear the item. Null for items without one (weapons,
    /// jewelry). Not saved: filled in from the item's installed weenie state.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<uint, uint>? Worn { get; set; }

    /// <summary>The slots the item keeps free while worn (stat 283): a robe the legs. Not saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public uint Precluded { get; set; }

    /// <summary>The species the item's own description names ("usable by Humans and Lugians"); empty when it names none. Not saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] UsableBy { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public EquipmentRequirements Requirements { get; set; } = new();

    /// <summary>Copies what comes from the item's definition rather than the save (see the properties above).</summary>
    public void TakeDefinitionFrom(SavedItem template)
    {
        // A crafted or graded item keeps its own (literal) name; anything else is named by its definition's own text.
        NativeName = CraftedRecipe != 0 || LootGrade > 0 || MaterialQuality != 0 || Authored ? null : template.NativeName; Icon = template.Icon;
        CraftTrait = template.CraftTrait; CraftTraitAmount = template.CraftTraitAmount;
        Hand = template.Hand; Preferred = template.Preferred; Secondary = template.Secondary;
        CombatMode = template.CombatMode; ShieldCombatMode = template.ShieldCombatMode;
        Worn = template.Worn; Precluded = template.Precluded; UsableBy = template.UsableBy;
        Requirements = template.Requirements;
    }

    /// <summary>
    /// The item's current lifetime stamp. The game treats an object with the id and stamp it was just told to destroy as
    /// the same, dead one, so every time an item is sent again (worn, unworn) it gets a new stamp. 0 means the stamp of the
    /// character's current world entry. Not saved.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ushort Instance { get; set; }

    public ushort InstanceFor(SavedCharacter owner) => Instance != 0 ? Instance : owner.Instance;

    /// <summary>
    /// The item object's position stamp: every parent change (<see cref="Script2002.Parent"/>, <see cref="Script2002.DeParent"/>)
    /// carries the next one, newer than any the game holds, since a CreateObject starts the object's stamps at 0. Not saved.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ushort PositionStamp { get; set; }

    /// <summary>
    /// The holding location this held item's model was last put at (<see cref="Script2002.Item"/>, <see cref="Script2002.Parent"/>;
    /// 0: none), so a change in the other hand that moves it can put it there anew (0.4.66). Not saved.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public uint HeldAt { get; set; }
}

/// <summary>Characters kept in one JSON file.</summary>
internal sealed class CharacterStore
{
    /// <summary>The game's character screen holds five characters an account.</summary>
    public const int DefaultPerAccount = 5;

    /// <summary>Characters an account may have on this world: five, or fewer when the world's rules.json says so (ServerRules.cs).</summary>
    public static int PerAccount => ServerRules.Current.MaxCharactersPerAccount is > 0 and var most ? Math.Min(most, DefaultPerAccount) : DefaultPerAccount;

    private readonly string _path;
    private readonly List<SavedCharacter> _characters;

    /// <summary>The full path of the saved-characters file.</summary>
    public string FilePath => _path;

    public CharacterStore(string path)
    {
        _path = Path.GetFullPath(path);
        // A damaged file stops the server here rather than being overwritten with an empty list.
        _characters = File.Exists(_path)
            ? JsonSerializer.Deserialize<List<SavedCharacter>>(File.ReadAllText(_path)) ?? []
            : [];
    }

    public int Count => _characters.Count;

    public IEnumerable<SavedCharacter> For(string account) =>
        _characters.Where(c => c.Account.Equals(account, StringComparison.OrdinalIgnoreCase));

    public SavedCharacter? Find(string account, InstanceId id) => For(account).FirstOrDefault(c => c.Id == id.id);

    public (CharGenResponse Response, SavedCharacter? Character) Create(string account, CharacterCreateMsg request)
    {
        var name = request.characterName.Trim();
        if (name.Length is < 1 or > 32 || !name.All(ch => char.IsAsciiLetter(ch) || ch is ' ' or '\'' or '-'))
            return (CharGenResponse.NameBanned, null);
        if (_characters.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return (CharGenResponse.NameInUse, null);
        if (For(account).Count() >= PerAccount)
            return (CharGenResponse.NoMoreSlots, null);
        if (Appearance.Find(request.species, request.sex) is null || request.physiqueTypeValues.Count > 32 ||
            request.physiqueTypeValues.Values.Any(v => !float.IsFinite(v)))
            return (CharGenResponse.Corrupt, null);

        var next = _characters.Count == 0 ? 1UL : _characters.Max(c => c.Id & 0xFFFFFFFF) + 1;
        var character = new SavedCharacter
        {
            Id = new InstanceId(InstanceId.IdType.Player, next).id,
            Account = account,
            Name = name,
            EntityDid = request.entityDid.id,
            StartArea = request.startArea,
            Species = request.species,
            Sex = request.sex,
            Class = request.classType,
            Implement = (uint)request.implement,
            Physique = request.physiqueTypeValues.ToDictionary(p => (uint)p.Key, p => p.Value),
            VitalsScale = KingslandScale.Target // the 2002 table's 100 health and 100 vigor (10 and 25 in Kingsland's units, when the curve is on)
        };
        // Its own start (0.4.69, StartingRoll): maximum health and vigor of 5 to 20 each, 20 to 100 experience to spend on its
        // skills, and one native retail weapon (Human bow, sword or staff; other species' sword); MODAC2_CLASSIC_START=1 keeps the start from before.
        if (!StartingRoll.Classic)
        {
            var start = StartingRoll.Roll(Random.Shared, character.Species == SpeciesType.Human);
            // The rolled 5 to 20 health and vigor belong to the curve's low numbers: with it off (the 2002 vitals) the level table's own start stands.
            if (KingslandScale.Enabled) { character.StartHealth = start.Health; character.StartVigor = start.Vigor; }
            character.AvailableExperience = start.Experience; character.StartWeapon = start.Weapon.ToString();
            character.Gold = start.Gold; // once, here: 35 to 75 pyreal gold
            if (ServerRules.Current.StartGold > 0) character.Gold = ServerRules.Current.StartGold; // the world's own start (rules.json)
            character.Health = character.HealthCap; character.Vigor = character.VigorCap;
            Log.Info($"{name} is made: maximum health {character.HealthCap}, vigor {character.VigorCap}, {start.Experience} experience to " +
                     $"spend on skills, a {start.Weapon.ToString().ToLowerInvariant()} to start with, and {character.Gold} pyreal gold.");
        }
        else if (ServerRules.Current.StartGold > 0) character.Gold = ServerRules.Current.StartGold;
        _characters.Add(character);
        Save();
        return (CharGenResponse.Ok, character);
    }

    /// <summary>Every saved character, for the host's commands.</summary>
    public IEnumerable<SavedCharacter> All => _characters;

    /// <summary>The character with this name on any account (names are unique on the server).</summary>
    public SavedCharacter? Named(string name) =>
        _characters.FirstOrDefault(c => c.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The host's destructive reset: the character keeps its name, account, body and look, and starts again as if just made
    /// (level 1, no experience, skills, items, gold, hunts, binding or saved position). Saves at once.
    /// </summary>
    public void ResetProgress(SavedCharacter character)
    {
        var fresh = new SavedCharacter();
        character.Position = null; character.Binding = null;
        character.Health = fresh.Health; character.Vigor = fresh.Vigor; character.VitalsScale = KingslandScale.Target;
        character.MaxHealth = fresh.MaxHealth; character.MaxVigor = fresh.MaxVigor;
        character.VitaePenalty = 0; character.VitaeProgress = 0;
        character.Level = fresh.Level; character.Gold = 0;
        character.Experience = 0; character.AvailableExperience = 0; character.SkillCredits = fresh.SkillCredits;
        character.Skills = new(); character.SkillExperience = new(); character.UntrainingSkill = 0; character.SkillCooldowns = new();
        character.QuestJournal.Clear();
        character.Effects.Clear(); character.ProfessionMastery = 0;
        character.ActiveHunts = new(); character.HuntCompletions = new();
        character.Hotbar = new(); character.HotbarCustomized = false;
        character.Items = new(); character.StarterGearGranted = false; character.StarterPotionGranted = false;
        character.GroundItems = new();
        character.DeathCorpses = new();
        character.CraftProgress = new(); character.KnownRecipes = new(); character.CraftReadyAt = default;
        character.CraftSkills = new(); character.TotalCraftExperience = 0; character.AvailableCraftExperience = 0; character.CraftLearningResetAt = default;
        character.Kingdom = ""; character.Patron = 0; character.AllegianceExperiencePassed = 0;
        Save();
    }

    public bool Delete(string account, InstanceId id)
    {
        var character = Find(account, id);
        if (character is null) return false;
        _characters.Remove(character);
        Save();
        return true;
    }

    public static CharacterEntry Entry(SavedCharacter character) => Entry(character, crown: true);

    public static CharacterEntry Entry(SavedCharacter character, bool crown) =>
        new(character.Id, character.Name, Appearance.VisualDesc(character, crown));

    public void Save()
    {
        var temporary = _path + ".tmp";
        // Antivirus, sync clients and readers can briefly prevent replacement on Windows.
        // Retry the durable write before failing the gameplay request; the existing save
        // remains intact if access never returns. Bound the total wait to 375 ms.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, _characters, new JsonSerializerOptions { WriteIndented = true });
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, _path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(25 << attempt);
            }
        }
    }
}

/// <summary>One character as the selection screen shows it.</summary>
internal sealed record CharacterEntry(ulong Id, string Name, byte[] Visual)
{
    /// <summary>Used when a creation request is refused.</summary>
    public static readonly CharacterEntry None = new(0, "", new byte[4]);
}

/// <summary>
/// The Legions client (7160) reads and writes character names as UTF-16, like AC2RE's CharacterIdentity (the 2002 client used one
/// byte per letter). This is AC2RE's CharacterSetMsg / CharGenVerificationMsg entry: id, name, seconds greyed out, appearance.
/// </summary>
/// <remarks>
/// Until 2026-12-09 the name went out one byte per letter with one extra zero word before the appearance. The extra word only made up
/// for the 4 bytes a 4 or 5 letter name falls short of UTF-16 (the client read the next dword as part of the name), so the screen
/// showed such a name as garbled glyphs, and a name of any other length put the rest of the entry (and every entry after it) out of step.
/// </remarks>
internal static class Wire2002
{
    public static void WriteEntry(AC2Writer data, CharacterEntry entry)
    {
        data.Write(entry.Id);
        data.Write(entry.Name, System.Text.Encoding.Unicode);
        data.Write(0u); // seconds greyed out
        data.Write(entry.Visual);
    }
}

internal sealed class CharacterListReply(string account, List<CharacterEntry> characters) : INetMessage
{
    public NetBlobId.Flag blobFlags => NetBlobId.Flag.OUT_OF_WORLD;
    public NetQueue queueId => NetQueue.EVENT;
    public MessageOpcode opcode => MessageOpcode.Login__CharacterSet;
    public OrderingType orderingType => OrderingType.UNORDERED;

    public void write(AC2Writer data)
    {
        data.Write((uint)characters.Count);
        foreach (var entry in characters)
            Wire2002.WriteEntry(data, entry);
        data.Write(0u); // no deleted characters
        data.Write(0u); // status
        // The slots the character screen shows: the world's limit, or more when the account already has more (a limit lowered later).
        data.Write((uint)Math.Max(CharacterStore.PerAccount, characters.Count));
        data.Write(account);
        data.Write(false); // useTurbineChat
        data.Write(true);  // hasLegions: local Legions variant, unlocks the Legions races
        // The Legions client's own check (ac2client 0x42cd81): choosing a Drudge with this word 0 is refused
        // ("ID_Character_Err_CanNotMakeDrudges"), and the avatar screen leaves the Drudge out. AC2RE's server sends 1.
        data.Write(1u);
    }
}

internal sealed class CharacterCreatedReply(CharGenResponse response, CharacterEntry entry) : INetMessage
{
    public NetBlobId.Flag blobFlags => NetBlobId.Flag.OUT_OF_WORLD;
    public NetQueue queueId => NetQueue.EVENT;
    public MessageOpcode opcode => MessageOpcode.Login__CharGenVerification;
    public OrderingType orderingType => OrderingType.UNORDERED;

    public void write(AC2Writer data)
    {
        data.WriteEnum(response);
        Wire2002.WriteEntry(data, entry);
        data.Write(0u); // weenieCharGenResult
    }
}

/// <summary>Server-to-client error shown on the character screen.</summary>
internal sealed class CharacterErrorReply(CharError error) : INetMessage
{
    public NetBlobId.Flag blobFlags => NetBlobId.Flag.OUT_OF_WORLD;
    public NetQueue queueId => NetQueue.EVENT;
    public MessageOpcode opcode => MessageOpcode.Login__CharacterError;
    public OrderingType orderingType => OrderingType.UNORDERED;
    public void write(AC2Writer data) => data.WriteEnum(error);
}
