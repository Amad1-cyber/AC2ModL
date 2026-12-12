// SPDX-License-Identifier: AGPL-3.0-only
// The examination request was recorded from the real 2002 game; the profile's node layout was read from the 2002 client's
// own code (see ExaminationReply.Profile). Pyrealium's build-7148 natives and AC2RE's 2017 definitions describe LATER
// clients and differ: their break nodes have no appearance word, the 2002 ones do.
using AC2RE.Definitions;
using MODAC2.WorldCraft;

namespace MODAC2.Server;

/// <summary>
/// An examine request from the game (<c>0x820A0007</c>): the object it names, and its own bytes, which the reply
/// echoes so the game can match the profile to the request it is waiting on.
/// </summary>
internal readonly record struct ExamineRequest(bool Clear, uint Kind, ulong Target, byte[] Native)
{
    public const uint ObjectKind = 0x40000002;

    /// <summary>
    /// The arguments are a native-object graph: five header words, the native type, the request's own words and a
    /// zero field count. The 2002 game (build 6330, checked against what it really sent) packs an object request as
    /// [kind][object id (two words)] and a request to clear the panel as [0]. Later clients put an admin word after
    /// the kind, and the newest add a tab word at the end; those are read too.
    /// </summary>
    public static bool TryRead(byte[] args, out ExamineRequest request)
    {
        request = default;
        if (args.Length is < 32 or > 64 || args.Length % 4 != 0) return false;
        uint Word(int index) => BitConverter.ToUInt32(args, index * 4);
        var last = args.Length / 4 - 1;
        // Word 2 is the id the game gave the request object; it counts up from some starting point and is never 0.
        if (Word(0) != 5 || Word(1) != 1 || Word(2) is 0 or uint.MaxValue || Word(3) != 0x44000100 || Word(4) != 0 ||
            Word(5) >> 16 != 0xFFFF || Word(last) != 0) return false;

        var native = args[24..^4];
        var kind = Word(6);
        if (kind == 0) { request = new ExamineRequest(true, 0, 0, native); return true; }
        if (kind != ObjectKind || native.Length < 12) { request = new ExamineRequest(false, kind, 0, native); return true; }
        // 12 bytes: [kind][id]. Longer: [kind][admin][id], then possibly the tab word 0x203.
        var at = native.Length == 12 ? 7 : 8;
        request = new ExamineRequest(false, kind, Word(at) | ((ulong)Word(at + 1) << 32), native);
        return true;
    }

    /// <summary>The request carries the panel's tab word (newer clients only), so the profile must end with it too.</summary>
    public bool Extended => Native.Length >= 20;
}

internal static class ExaminationReply
{
    public const uint ProfileCall = 0x820A0009;
    private const int MaxLines = 12, MaxLineLength = 480;

    // A text node's appearance word is its colour, not a style key (0.4.77, your "the text must be white"): the 2002 client
    // unpacks it with RGBAColor's reader (ac2client.exe 0x5BC7A0, then 0x45C180) as alpha, red, green, blue from the high
    // byte down. Until 0.4.73 it was 0x33BE4035 (red BE, a fifth opaque: the red you saw) and from 0.4.73 0x7004964A (green
    // 96, under half opaque: the green you saw). Now fully opaque white, so it reads in any climate; the panel keeps its own
    // font. @examinestyle 1 to 4 picks one of these, kept with the character.
    internal static readonly (uint Key, string Look)[] Styles =
    [
        (0xFFFFFFFF, "white"),
        (0xFFFFF2CC, "warm white"),
        (0xFFFFE066, "pale gold"),
        (0xFFBFE4FF, "pale sky blue"),
    ];
    internal static uint StyleFor(SavedCharacter? reader) =>
        reader is { ExamineColour: >= 1 and <= 4 } ? Styles[reader.ExamineColour - 1].Key : Styles[0].Key;

    /// <summary>
    /// The profile as the 2002 client reads it (read from the client's own code, ExaminationProfile at 0x59B6D0 and
    /// ExaminationDataNode at 0x59B720 in ac2client.exe): the request it answers, then a count, then the nodes, and nothing
    /// after. EVERY node is <c>[type][order][appearance]</c> followed by its value: text nodes carry a StringInfo, and a
    /// break (or a tab) carries nothing but still has the appearance word. Until 0.4.6 the breaks were written without it,
    /// which shifted every word after the first break, so the game threw the whole reply away and the examine panel
    /// stayed on "Waiting for response from server".
    /// </summary>
    public static RawMessage Profile(ExamineRequest request, StringInfo name, IEnumerable<string> lines, uint? style = null)
    {
        var rowStyle = style ?? Styles[0].Key;
        var rows = lines.Select(Clean).Where(line => line.Length > 0).Take(MaxLines).ToList();
        return Script2002.Call(ProfileCall, Script2002.Build(w =>
        {
            foreach (var word in new uint[] { 5, 1, 1, 0x44000100, 0, 0xFFFF0099 }) w.Write(word);
            w.Write(request.Native);                         // the request, exactly as the game sent it
            w.Write((uint)((rows.Count + 1) * 2));           // every row is a text node followed by a break
            uint order = 0;
            Row(w, ref order, rowStyle, name);
            foreach (var row in rows) Row(w, ref order, rowStyle, new StringInfo(row));
            w.Write(0u);                                     // the profile's last word (AC2RE ExaminationProfile.unk1; the reference sends 0)
            w.Write(0u);                                     // the object's field count
        }));
    }

    private static void Row(AC2Writer w, ref uint order, uint style, StringInfo text)
    {
        // The Legions client's node layout (AC2RE ExaminationDataNode): a string is type, order, appearance, text; a break is only its
        // type and order. The 2002 game's break also carried an appearance word; sent to the Legions client it shifted every word after
        // the first break, so the reply was thrown away and the panel stayed on "Waiting for response from server" for everything examined.
        w.Write(0x40000004u); w.Write(order++); w.Write(style); text.write(w);
        w.Write(0x40000006u); w.Write(order++);
    }

    private static string Clean(string line)
    {
        var text = new string(line.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length > MaxLineLength ? text[..MaxLineLength] : text;
    }
}

internal sealed partial class GameServer
{
    private static readonly (uint Slot, string Name)[] EquipmentSlots =
    [
        (0x1, "Head"), (0x2, "Torso"), (0x4, "Back"), (0x8, "Legs"), (0x10, "Feet"), (0x20, "Hands"),
        (0x40, "Main hand"), (0x80, "Off hand"), (0x100, "Ring I"), (0x200, "Ring II"), (0x400, "Neck")
    ];

    private int _examineRequestsLogged;

    /// <summary>The examine panel asks about whatever is selected and waits until it is answered.</summary>
    private void HandleExamine(Connection client, byte[] arguments)
    {
        if (_examineRequestsLogged < 3)
        {
            _examineRequestsLogged++; // the first few are written out in full, to check the layout against the real game
            Log.Info($"Examine request ({arguments.Length} bytes): {Convert.ToHexString(arguments)}");
        }
        if (!ExamineRequest.TryRead(arguments, out var request))
        {
            Log.Info($"An examine request from {client.Playing!.Name} could not be read ({arguments.Length} bytes).");
            return;
        }
        if (request.Clear) { client.Examined = 0; return; } // the panel clears its request when nothing is selected
        if (request.Kind == ExamineRequest.ObjectKind) client.Examined = request.Target;

        var (name, lines) = request.Kind == ExamineRequest.ObjectKind
            ? Describe(client, request.Target)
            : (new StringInfo("Details"), ["No details are available for this."]);
        client.Send(ExaminationReply.Profile(request, name, lines, ExaminationReply.StyleFor(client.Playing)));
    }

    /// <summary>What the examine panel shows for one object this client may look at.</summary>
    private (StringInfo Name, List<string> Lines) Describe(Connection client, ulong id)
    {
        var self = client.Playing!;

        var person = self.Id == id
            ? self
            : client.Visible.Contains(id) ? _clients.Values.FirstOrDefault(other => other.SceneReady && other.Playing?.Id == id)?.Playing : null;
        if (person is not null)
        {
            var about = PersonLines(person, person == self);
            if (person.Kingdom.Length > 0) about.Add($"Pledged to the {person.Kingdom}.");
            if (CharacterById(person.Patron) is { } patron) about.Add($"Sworn to {patron.Name}.");
            if (person == self)
            {
                var armour = ArmourOf(self);
                about.Add(armour > 0 ? $"Armour {armour}: creatures' blows do {ArmourRule.Percent(armour)}% of their damage." : "Armour 0 (nothing worn on the body).");
            }
            return (new StringInfo(person.Name), about);
        }

        var owned = self.Items.FirstOrDefault(item => item.Id == id);
        if (owned is not null && IsManual(owned)) return (ItemName(owned), [MODAC2.UI.BeginnersManualText.Subtitle + ".", .. MODAC2.UI.BeginnersManualText.SectionRows()]);
        if (owned is not null) return (ItemName(owned), ItemLines(self, owned, owned.Equipped != 0 ? EquippedWhere(owned) : "In your backpack."));

        var loot = _corpseLoot.Values.Where(corpse => corpse.Owner == self.Id).SelectMany(corpse => corpse.Items)
            .FirstOrDefault(item => item.Id == id);
        if (loot is not null) return (ItemName(loot), ItemLines(self, loot, "In the loot container."));

        // The open shop window (ShopWindowGameplay.cs): a title says what it does; a ware shows its price first.
        if (client.ShopItems.TryGetValue(id, out var ware))
        {
            if (ware.Offer < 0) return (new StringInfo(ware.Shown.Name), ShopTitleLines(client, ware.Offer));
            if (_world?.Population.Actors.TryGetValue(client.ShopWindowVendor, out var seller) == true && ware.Offer < seller.StoreOffers.Count)
            {
                var offer = seller.StoreOffers[ware.Offer];
                return (new StringInfo(offer.Name), [$"Price: {ShopPrice(offer)}", $"Sold by {seller.Name}: take it from the window to buy it.",
                    .. ItemLines(self, ware.Shown, "In the vendor's window.")]);
            }
        }

        // The open crafting bench (CraftBenchWindow.cs): a tab says what it opens; a recipe, what it takes, makes and risks.
        if (client.BenchItems.TryGetValue(id, out var bench)) return (new StringInfo(bench.Shown.Name), BenchLines(client, bench.Code));

        if (_world?.Population.Actors.TryGetValue(id, out var actor) == true && client.Visible.Contains(id))
            return actor.CraftGroundItem is { } ground
                ? (new StringInfo(actor.Name), ItemLines(self, ground, "On the ground."))
                : (actor.NativeName ?? new StringInfo(actor.Name), ActorLines(self, actor));

        return (new StringInfo("Unknown"), ["That object is not available to examine."]);
    }

    private static StringInfo ItemName(SavedItem item) => item.NativeName ?? new StringInfo(item.Name);

    private static string EquippedWhere(SavedItem item) => item.Equipped switch
    {
        0x40 => "Equipped in your main hand.",
        0x80 => "Equipped in your off hand.",
        var slot when Apparel.IsSlot(slot) => $"Worn on your {Apparel.SlotName(slot)}.",
        _ => "Equipped."
    };

    /// <summary>
    /// A weapon's damage and pace for the one examining it (0.4.60, your "examine weapons to show the damage range"): the whole
    /// points a basic blow with it does at their level (with this weapon's own bonus and their effects now), its critical blow's
    /// most, and its seconds a blow. A Game Master's every attack does GameMasterRules.Blow.
    /// </summary>
    private IEnumerable<string> WeaponLines(SavedCharacter self, SavedItem weapon)
    {
        var kind = Weapons.Of(weapon);
        if (self.GameMaster) { yield return $"Damage: {GameMasterRules.Blow} with every attack (GM mode)."; }
        // A starting weapon (0.4.69): its own damage at every level; a bought weapon grows with its wielder.
        else if (Weapons.Fixed(weapon))
            yield return $"Damage: {weapon.DamageLow}-{weapon.DamageHigh} a blow at every level ({kind.Name}; critical blows up to {CriticalHits.Damage(weapon.DamageHigh)}). " +
                         "A starting weapon: an armsmonger's weapon grows with you.";
        else
        {
            var standard = EffectDamage(self.Effects, BalancedPlayerDamage((uint)(8 + self.Level * 2 + Math.Max(0, weapon.Bonus))));
            // The range every blow is rolled in (Weapons, 0.4.66: an average blow of 3 is 2-4, not the 2-2 it showed before).
            var (low, high) = Weapons.Range(weapon, standard, self.Level);
            yield return $"Damage: {low:#,0}-{high:#,0} a blow at your level {self.Level} ({kind.Name}; critical blows up to {Weapons.Range(weapon, CriticalHits.Damage(standard), self.Level).High:#,0}).";
        }
        yield return $"Speed: {CraftWeaponSeconds(weapon):0.##} seconds a blow ({Weapons.Pace(weapon)}).";
    }

    private List<string> ItemLines(SavedCharacter self, SavedItem item, string where)
    {
        var lines = new List<string> { where };
        if (item.Quantity > 1) lines.Add($"Quantity: {item.Quantity}.");
        if (item.CraftTrait > 0) lines.Add($"Crafting rating per unit: {item.MaterialRating}.");
        if (item.CraftColours is { Count: > 0 }) lines.Add("This item has been dyed.");
        if (item.CraftBonuses is { Count: > 0 } bonuses)
            foreach (var (stat, bonus) in bonuses.Where(p => p.Value.Current is not null).Select(p => (p.Key, p.Value.Current!)))
                lines.Add($"Crafting enhancement: {bonus.Magnitude:0.#}% {stat switch
                {
                    0x40258 => "damage", 0x40259 => "attack speed", 0x40261 => "vigor savings",
                    0x40262 => "armour", 0x40263 => "shorter combat delay", _ => "bonus"
                }}.");
        if (item.Property is { } property)
            lines.Add($"{(property.Title.Length > 0 ? char.ToUpperInvariant(property.Title[0]) + property.Title[1..] : "Property")}: +{item.PropertyBonus(property.Stat):0.#}% {property.Stat switch
            {
                0x40258 => "weapon damage", 0x40259 => "weapon speed", 0x40261 => "vigor savings", _ => "armour"
            }} (a 2002 treasure property).");
        // (Until 1.0.1 the line ended with the property's script name, "Eff_Tsys_Item_Damage_Fleshrippe..." cut off mid-word: your "that
        // information examination has an error in it". The title says what it is.)
        // A weapon's damage range and pace in the examiner's hand (Weapons, 0.4.60); a shield is not swung.
        if (Weapons.IsWeapon(item)) lines.AddRange(WeaponLines(self, item));
        if (item.CraftedRecipe != 0) lines.Add($"Crafted by {item.CraftedBy}, recipe {item.CraftedRecipe}; Kingsland quality bonus +{item.CraftQuality} weapon damage or armour.");
        if (item.LootGrade > 0) lines.Add($"Treasure grade: {TreasureCatalog.Grades[Math.Min(item.LootGrade, TreasureCatalog.MaximumGrade)]}, +{item.LootGrade} {(item.Implement != 0 ? "weapon damage when held" : "armour when worn")} (Kingsland's rule).");
        // An authored item's own words (the Hollow Crown: "Welcome to Kingsland").
        if (item.Text.Length > 0) lines.Add(item.Text);
        var armoury = ArmouryOf(item);
        // The armoury's pieces (0.4.77): the metal's bonus, a sword's element, who it is made for.
        if (armoury is not null)
        {
            if (armoury.MaterialBonus > 0)
                lines.Add($"Metal: {armoury.Material}, +{armoury.MaterialBonus} {(armoury.Piece == ArmouryPiece.Sword ? "damage a blow" : "armour")} " +
                          "(copper +2, iron +3, silver +4, steel +5, gold +6).");
            else if (armoury.Material.Length > 0) lines.Add($"Material: {armoury.Material}.");
            if (FoundArmour(armoury) > 0)
            {
                if (item.CraftedRecipe != 0)
                    lines.Add($"Crafted: the full armour of its kind and {item.CraftQuality} quality besides, a higher grade than the same piece found.");
                else if (item.ArmourOverride >= 0 && item.ArmourOverride <= FoundArmour(armoury))
                    lines.Add($"Found: a lower grade, {FoundPercent}% of the armour of the same piece forged at a forge (the Crafting Hall of Arwic makes it whole, and better).");
            }
            if (armoury.Element != ArmouryElement.None)
                lines.Add($"Element: {ArmouryCatalog.Describe(armoury.Element)}. Every blow also does a fifth more (at least 1 point) as {ArmouryCatalog.Describe(armoury.Element)} damage.");
            if (armoury.Set.Length > 0) lines.Add($"Set: {armoury.Set}. Made for Human men and women.");
            if (armoury.Piece == ArmouryPiece.Shoulders) lines.Add("Worn on the back: it counts for armour, but the 2002 bodies have no shoulder model, so it is not drawn.");
        }
        else if (item.ArmourOverride >= 0) lines.Add($"Defense {item.ArmourOverride}.");
        if (item.ExperienceBonus > 0) lines.Add($"Receive {item.ExperienceBonus}% bonus experience when worn.");
        if (item.Bonded) lines.Add("Attuned to you: it stays with you when you die and cannot be given away.");
        var slots = EquipmentSlots.Where(s => (item.Mask & s.Slot) != 0).Select(s => s.Name).ToList();
        // A weapon or shield is held, not worn (1.0.1).
        if (slots.Count > 0) lines.Add(((item.Mask & 0xC0) != 0 && (item.Mask & ~0xC0u) == 0 ? "Held in: " : "Worn in: ") + string.Join(", ", slots));
        // Clothing and armour fit only the bodies their worn table names.
        if (item.Worn is { Count: > 0 } worn) lines.Add($"Made for {Apparel.Wearers(worn)}.");
        if (item.UsableBy.Length > 0) lines.Add($"Usable by {ItemSpecies.Plural(item.UsableBy)}.");
        if ((item.Mask & BodyArmourSlots) != 0)
            lines.Add($"Armour {BodyArmourValue(item)} when worn (Kingsland's armour rule).");
        else if (ShieldValue(item) is { } shield) lines.Add($"Armour {shield} carried in the off hand (Kingsland's armour rule); a better shield blocks more often.");
        return lines;
    }

    private static List<string> PersonLines(SavedCharacter c, bool self)
    {
        var lines = new List<string> { c.Species.ToString(), $"Level {c.Level}", $"Health: {c.Health} / {c.HealthCap}" };
        if (c.Health == 0) lines.Add("Dead");
        if (c.GameMaster) lines.Add(self ? $"GM mode: {GameMasterRules.Summary} (@gm off to play without it)." : "Game Master.");
        // Kingsland's attributes (0.4.69, your "assessable in the Examine player screen"), for anyone examined.
        if (CharacterAttributes.Enabled) lines.Add($"Attributes: {CharacterAttributes.Line(c.Attributes)}"); // (none in the 2002 game: off since 0.4.93)
        if (!self) return lines;
        lines.Add($"Vigor: {c.Vigor} / {c.VigorCap}");
        lines.Add(c.VitaePenalty == 0 ? "You are currently at full vitae." : $"Your Vitae is at {Vitae.Percent(c.VitaePenalty)}.");
        // Two to a line (0.4.69): the panel shows 12 rows, and the attributes took one.
        lines.Add($"Experience: {c.Experience} ({c.AvailableExperience} to spend on skills)");
        lines.Add($"Gold: {c.Gold}; skill credits: {c.SkillCredits}");
        if (c.Binding is not null) lines.Add("Bound to a lifestone.");
        return lines;
    }

    private List<string> ActorLines(SavedCharacter self, WorldActor actor)
    {
        var lines = new List<string>();
        if (actor.IsCreature)
        {
            // Which dungeon it is the warden of (1.0.1, your "there is no Warden inside": an Elder creature did not say it was the warden).
            if (actor.WardenOf is { } guarded) lines.Add($"The warden of {guarded}.");
            if (actor.Health == 0)
            {
                lines.Add("Defeated.");
                lines.Add(!_corpseLoot.TryGetValue(actor.Id, out var loot) ? "There is nothing to loot."
                    : loot.Owner == self.Id ? "You can loot this corpse." : "You cannot loot this corpse.");
            }
            else
            {
                lines.Add($"Level {actor.Level}");
                lines.Add($"Health: {actor.Health} / {actor.Maximum}");
                lines.Add($"Chance to hit this target: {Math.Round(CombatRules.PlayerHitChance(self, actor) * 100)}%");
            }
            return lines;
        }
        if (actor.IsLifestone) lines.Add("Lifestone. Double-click nearby to bind here.");
        else if (actor.IsPortal)
        {
            lines.Add("Portal. Double-click nearby to travel.");
            if (actor.RequiredLevel > 1) lines.Add($"Requires level {actor.RequiredLevel}.");
        }
        else if (actor.IsNpc)
        {
            if (actor.Description.Length > 0) lines.Add(actor.Description);
            // One plain way to deal with them (1.0.1: a person's panel said "Double-click to ask about it." and then "Double-click to hear
            // what it has to say.", and a long @topics line under both, your "examinations show corrupt typings").
            var person = IsPerson(actor) && NamedLikeAPerson(actor);
            if (!actor.Description.Contains("Double-click", StringComparison.OrdinalIgnoreCase))
                lines.Add(person ? "Double-click to talk." : "Double-click to use it.");
            if (actor.Topics.Count > 0) lines.Add($"@topics lists what you can @ask {(person ? "them" : "it")} about.");
        }
        else if (_world?.Population.Shards.Of(actor.Id) is { } shard)
        {
            // A vault's story shard (VaultShards.cs, 0.4.60).
            lines.Add(shard.Title.Length > 0 ? $"{shard.Title}: {shard.Story}" : shard.Story);
            lines.Add("Double-click it, or come near, to see its vision of Dereth's past.");
        }
        else lines.Add(actor.Description.Length > 0 ? actor.Description : "A part of the world.");
        return lines;
    }
}
