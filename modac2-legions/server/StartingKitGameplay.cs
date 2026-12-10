// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// A new character's kit (0.4.69, your "add player creation start inventory: a random weapon from unholy/holy weapons 1 to 2 damage,
/// 2 health draughts, 2 vigor draughts, 1 cabbage and 1 bread loaf, 1 death sigil, clothes that are cloth hat and cloth gloves and
/// boots, a cloth tunic and cloth pantaloons"), given once, at its first entry, with the 35 to 75 pyreal gold its roll gave it
/// (StartingRoll):
/// <list type="bullet">
/// <item>the native starter weapon its roll chose: a Human bow, sword or staff, or the Lugian or Tumerok starter sword. The 2002
/// item definition supplies its model and weapon kind; it is held in the main hand and bonded to its owner;</item>
/// <item>two Healing Draughts, two Vigor Draughts, a Cabbage and a Bread Loaf (content/consumables.json), a Death Sigil and a Torch (the dark of the dungeons), in the
/// pack;</item>
/// <item>a cloth hat, gloves, boots, tunic and pantaloons, worn and attuned: the game's own starter pieces for the species under
/// Kingsland's names. The 2002 data has no hat at all, so the hat is the Hollow Crown's base (worn on the head, which the game
/// takes), and draws nothing until it has a look of its own.</item>
/// </list>
/// MODAC2_CLASSIC_START=1 (the replays) keeps the test start from before: the species' three weapons and the health potion.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>The hat's item: the Toadfang Earring, worn on the head as the Hollow Crown is.</summary>
    private const uint ClothHatBase = 0x470011B8;

    /// <summary>
    /// The kit clothes' pack icons (0.4.71, your "starter items must have different icons each"). Every piece of clothing and armour
    /// in the 2002 data has the same question-mark icon (0x4100034B), and the hat's base is a ring, so each is lent the picture of
    /// another item that looks like it: the Gear Knight Helm's helm, Mimbu Armor's vest, Mimbu Skin's cloth, Gigurath Hoof's boot
    /// shape and Moarsman Claws' hand. Icons of their own are for the generated icons (the checklist).
    /// </summary>
    private static readonly (string Name, string Icon)[] KitIcons =
        [("Cloth Hat", "0x41005347"), ("Cloth Tunic", "0x41001A98"), ("Cloth Pantaloons", "0x41001A9B"), ("Cloth Boots", "0x41005346"), ("Cloth Gloves", "0x41005343")];

    /// <summary>The kit's clothes for each species: the slot, the game's own piece, and Kingsland's name. Every piece fits both
    /// bodies of its species (its worn table); the Humans' gloves are the Padded Gloves, the Starter Gauntlets fitting only women.</summary>
    private static readonly Dictionary<SpeciesType, (uint Slot, uint Entity, string Name)[]> KitClothes = new()
    {
        [SpeciesType.Human] = [(0x2, 0x47000EF8, "Cloth Tunic"), (0x8, 0x47000EF9, "Cloth Pantaloons"), (0x10, 0x47000EFA, "Cloth Boots"), (0x20, 0x47000FDB, "Cloth Gloves")],
        [SpeciesType.Lugian] = [(0x2, 0x47001396, "Cloth Tunic"), (0x8, 0x47001395, "Cloth Pantaloons"), (0x10, 0x47001131, "Cloth Boots"), (0x20, 0x47001132, "Cloth Gloves")],
        [SpeciesType.Tumerok] = [(0x2, 0x47000EFD, "Cloth Tunic"), (0x8, 0x47001135, "Cloth Pantaloons"), (0x10, 0x4700112B, "Cloth Boots"), (0x20, 0x47001008, "Cloth Gloves")],
    };

    /// <summary>The colour chosen at creation that a kit cloth piece is drawn in (Appearance.VisualDesc): the shirt's for the tunic,
    /// the pants' for the pantaloons, the boots' for the boots and gloves; null for anything else, which keeps its own.</summary>
    internal static PhysiqueType? KitClothColour(uint entity) =>
        KitClothes.Values.SelectMany(pieces => pieces).Where(piece => piece.Entity == entity).Select(piece => piece.Slot).FirstOrDefault() switch
        {
            0x2 => PhysiqueType.ShirtClothingColor,
            0x8 => PhysiqueType.PantsClothingColor,
            0x10 or 0x20 => PhysiqueType.BootsClothingColor,
            _ => null,
        };

    /// <summary>The kit's consumables: content/consumables.json's own, by name, and how many.</summary>
    private static readonly (string Name, int Count)[] KitProvisions = [("Healing Draught", 5), ("Vigor Draught", 2), ("Cabbage", 1), ("Bread Loaf", 1)];

    /// <summary>The installed 2002 starter weapon for the rolled family. Only Humans have all three in their starter set.</summary>
    /// <summary>The Apprentice Staff that is a stave (implement 0x40000): the Human staff attack Mind Lash takes only a stave.</summary>
    internal const uint StaveStaff = 0x47000F0A;
    /// <summary>The Apprentice Staff that is an orb (implement 0x200000), the Human starting staff until 1.0.1.</summary>
    internal const uint OrbStaff = 0x470007E0;

    internal static uint KitWeapon(SpeciesType species, string kind) => species switch
    {
        SpeciesType.Human => kind switch
        {
            nameof(StartingRoll.Weapon.Bow) => 0x470007EDu,
            nameof(StartingRoll.Weapon.Staff) => StaveStaff, // (1.0.1: was the orb 0x470007E0, which Mind Lash does not take)
            _ => 0x470007EEu,
        },
        SpeciesType.Lugian => 0x47000809u,
        SpeciesType.Tumerok => 0x470007F5u,
        _ => 0,
    };

    /// <summary>The kit weapon of a kind; a species with none of its own (the Legions Empyrean and Drudge) uses the Human one. A species with a single
    /// starter sword (Lugian, Tumerok) has only that, so no staff or bow is added for it.</summary>
    internal static uint KitWeaponOrHuman(SpeciesType species, string kind) => species switch
    {
        SpeciesType.Human => KitWeapon(species, kind),
        SpeciesType.Lugian or SpeciesType.Tumerok => kind == nameof(StartingRoll.Weapon.Sword) ? KitWeapon(species, kind) : 0u,
        _ => KitWeapon(SpeciesType.Human, kind),
    };

    /// <summary>The native head piece each species' starter hat is drawn as (the plainest of the Legions data's, by name), when it has a look for the body.</summary>
    private static readonly Dictionary<SpeciesType, string[]> StarterHats = new()
    {
        [SpeciesType.Human] = ["Soft Leather Helm", "Cuirboulli Helm", "Flared Helm"],
        [SpeciesType.Empyrean] = ["Soft Leather Helm", "Cuirboulli Helm", "Brocaded Helm"],
        [SpeciesType.Lugian] = ["Scout Heaume", "Skirmisher Heaume", "Storm Heaume"],
        [SpeciesType.Tumerok] = ["Savage Shako", "Tribal Shako", "Thorned Shako"],
        [SpeciesType.Drudge] = ["Round Helm", "Dented Helm", "Dimpled Helm"],
    };

    /// <summary>The head piece template a species' starter hat is drawn as, or null when the data has none for the body.</summary>
    internal SavedItem? StarterHat(SpeciesType species, SexType sex)
    {
        if (_world is null || !StarterHats.TryGetValue(species, out var names)) return null;
        var key = Apparel.Key(species, sex);
        foreach (var name in names)
            if (_world.Population.Wearables.Values.Where(t => t.Name == name && (t.Mask & 0x1) != 0 && t.Worn?.ContainsKey(key) == true).OrderBy(t => t.Entity).FirstOrDefault() is { } found)
                return found;
        return null;
    }

    /// <summary>At start-up: the kit clothes' own icons, for kits given now and clothes already worn (re-applied at each login).</summary>
    private void ActivateKitIcons()
    {
        foreach (var (name, icon) in KitIcons)
            if (KnownIcon(icon) is var own and not 0) _ownIcons[name] = own;
            else Log.Warn($"Starting kit: icon {icon} for the {name} is not an image this game's data draws.");
        // The Beginner's Manual's parchment (ManualGameplay.cs): kept at every login, as the kit clothes' icons are.
        _ownIcons[MODAC2.UI.BeginnersManualText.Title] = ManualIcon;
    }

    /// <summary>Gives the kit; false when the installed data has not its weapon (the start from before is given then).</summary>
    private bool GiveStartingKit(SavedCharacter character, string kind)
    {
        if (_world is null) return false;
        var templates = _world.Population.ItemTemplates;
        var entity = KitWeaponOrHuman(character.Species, kind);
        // Give the installed 2002 record itself, without a Kingsland-authored holy/unholy name or description.
        // Old saved rolls (Dagger/Wand) are converted to the new native family for their species.
        var nativeKind = kind switch { "Dagger" => nameof(StartingRoll.Weapon.Sword), "Wand" => nameof(StartingRoll.Weapon.Staff), _ => kind };
        // The weapon in hand is the sword or the staff (a rolled bow goes in the pack with the others, below).
        var heldKind = nativeKind == nameof(StartingRoll.Weapon.Bow) ? nameof(StartingRoll.Weapon.Sword) : nativeKind;
        entity = KitWeaponOrHuman(character.Species, heldKind);
        var weapon = templates.GetValueOrDefault(entity) ?? StartingWeapon(character, heldKind);
        if (weapon is null) return false;
        var given = new List<string>();
        SavedItem Add(SavedItem template, string? name = null, uint equipped = 0, bool bonded = false)
        {
            var item = new SavedItem { Id = NextCharacterItemId(character), Entity = template.Entity, Visual = template.Visual,
                Implement = template.Implement, Mask = template.Mask, Hand = template.Hand, Name = name ?? template.Name };
            // Everything the definition says (its icon, slots, worn look by species), as a purchase gets it.
            item.TakeDefinitionFrom(template);
            item.Authored = template.Authored || name is not null; item.Text = template.Text;
            item.Equipped = equipped; item.Bonded = bonded || template.Bonded;
            character.Items.Add(item);
            given.Add(item.Name);
            return item;
        }
        var held = Add(weapon, equipped: 0x40, bonded: true);
        // 9 December 2026, your "new player characters must start with a starter sword/staff and bow": besides the weapon in hand, a
        // character that can use them also carries the starter staff and the starter bow, bonded (a species with no starter pieces
        // of its own is lent the Human ones, as the weapon roll is).
        foreach (var extra in new[] { nameof(StartingRoll.Weapon.Sword), nameof(StartingRoll.Weapon.Staff), nameof(StartingRoll.Weapon.Bow) })
        {
            var extraEntity = KitWeaponOrHuman(character.Species, extra);
            if (extraEntity == 0 || extraEntity == weapon.Entity || character.Items.Any(i => i.Entity == extraEntity)) continue;
            if (templates.GetValueOrDefault(extraEntity) is { } extraTemplate) Add(extraTemplate, bonded: true);
        }
        // 1 to 2 a blow is a weapon of the curve's low numbers (KingslandScale); with the curve off (the 2002 vitals, 0.4.93) it is the 2002 weapon, at its own damage.
        if (KingslandScale.Enabled)
        {
            held.DamageLow = 1; held.DamageHigh = 2;
            held.Text = (held.Text.Length > 0 ? held.Text + " " : "") + "A starting weapon: 1 to 2 damage a blow.";
        }
        foreach (var (name, count) in KitProvisions)
        {
            var offer = templates.Where(t => t.Key >= ConsumableOfferBase && t.Key < ConsumableOfferBase + 0x100 && t.Value.Name == name).Select(t => t.Value).FirstOrDefault();
            if (offer is null) { Log.Warn($"Starting kit: content/consumables.json has no {name}; it is left out."); continue; }
            for (var n = 0; n < count; n++) Add(offer);
        }
        if (templates.TryGetValue(DeathSigilOffer, out var sigil)) Add(sigil);
        // A torch (1 December 2026, your "All players must start with a torch at creation"): the dungeons are dark (TorchGameplay.cs).
        if (templates.TryGetValue(TorchEntity, out var torch)) Add(torch); else Log.Warn("Starting kit: this game's data has no Torch; it is left out.");
        // The clothes, worn: the species' own starter pieces under Kingsland's names, then the hat on the head.
        var body = Apparel.Key(character.Species, character.Sex);
        foreach (var (slot, piece, name) in KitClothes.GetValueOrDefault(character.Species) ?? [])
            if (templates.TryGetValue(piece, out var cloth) && cloth.Worn?.ContainsKey(body) == true) Add(cloth, name, slot, bonded: true);
        // The hat: a native head piece of the Legions data that has a worn look for this body (the Earring it was based on has none, so the
        // hat drew nothing), under the hat's own name.
        if (StarterHat(character.Species, character.Sex) is { } hatLook) Add(hatLook, "Cloth Hat", 0x1, bonded: true).Text = "A plain hat.";
        else if (templates.TryGetValue(ClothHatBase, out var hatBase)) Add(hatBase, "Cloth Hat", 0x1, bonded: true).Text = "A plain cloth hat.";
        if (NewManual(character) is { } manual) { character.Items.Add(manual); given.Add(manual.Name); } // the Beginner's Manual (ManualGameplay.cs)

        Log.Info($"{character.Name} starts with {held.Name} ({nativeKind.ToLowerInvariant()}, {(KingslandScale.Enabled ? "1 to 2 damage" : "its own damage")}, attuned, in hand), " +
                 $"{string.Join(", ", given.Skip(1))}, and {character.Gold} pyreal gold.");
        return true;
    }
}
