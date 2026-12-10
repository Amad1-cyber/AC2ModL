// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Pack icons for the items the 2002 data leaves with its one question mark (0.4.92, your "improve inventory all items icons imagery
/// and quality"): the gathering tools, the crucibles, the vials, the axes, clubs and daggers, the kite shield. The data has no pictures
/// for them, so each is lent the picture of an item that looks like it (<see cref="KnownIcon"/> accepts only an image the installed
/// data already draws, so the lent icon works in every client copy). The armoury's pieces are done by their slot in
/// <c>ActivateArmoury</c>; this pass takes what is still the question mark afterwards, by a word of the item's name.
/// </summary>
internal sealed partial class GameServer
{
    /// <summary>The game's question mark: every definition that has no picture of its own draws it.</summary>
    internal const uint QuestionMarkIcon = 0x4100034B;

    /// <summary>A word of an item's name (whole word, any position) and the picture lent for it, most specific first.</summary>
    private static readonly (string Word, string Icon)[] LentIcons =
    [
        ("Pickaxe", "0x41001B15"), ("Chisel", "0x41001B15"), ("Mattock", "0x41001B15"), ("Pick", "0x41001B15"),
        ("Hatchet", "0x41001B30"), ("Axe", "0x41001B30"),
        ("Hammer", "0x41000740"), ("Club", "0x41000740"), ("Mace", "0x41000740"), ("Flail", "0x41000740"),
        ("Shortsword", "0x41004430"), ("Sword", "0x41004430"), ("Blade", "0x41004430"),
        ("Dagger", "0x41001B17"), ("Knife", "0x41001B17"),
        ("Crucible", "0x41001A99"), ("Vial", "0x4100430C"),
        ("Ring", "0x41005478"), ("Cesta", "0x410005C1"), ("Bracers", "0x410005C1"),
        ("Shield", "0x410009C6"), ("Bow", "0x4100080A"),
        // The game's own plain armour of the other races (the armoury's pieces already have theirs, by slot).
        ("Helm", "0x41005347"), ("Helmet", "0x41005347"), ("Hood", "0x41005347"), ("Coif", "0x41005347"), ("Hat", "0x41005347"), ("Cap", "0x41005347"),
        ("Pauldron", "0x41005348"), ("Pauldrons", "0x41005348"), ("Spaulders", "0x41005348"), ("Mantle", "0x41005348"),
        ("Gauntlets", "0x410005C1"), ("Gloves", "0x410005C1"),
        ("Breastplate", "0x41000694"), ("Cuirass", "0x41000694"), ("Hauberk", "0x41000694"), ("Jerkin", "0x41001A98"), ("Tunic", "0x41001A98"),
        ("Boots", "0x410048D0"), ("Sabatons", "0x410048D0"), ("Sandals", "0x410048D0"), ("Moccasins", "0x410048D0"), ("Shoes", "0x410048D0"),
        ("Robe", "0x410005B8"), ("Jacket", "0x410005B8"), ("Broadsword", "0x41004430"),
        ("Greaves", "0x41000682"), ("Leggings", "0x41000682"), ("Kilt", "0x41000682"), ("Tailguard", "0x41000682"), ("Pantaloons", "0x41000682"),
        // 1.0.1 (your "there are a lot of items that are "?" ... create as many as the identified item it is, as an icon"): the kinds
        // the list above left on the question mark (234 of the data's definitions, among them the torch every character starts with,
        // the starter shirt and pants, every staff, scepter, wand and focus), each lent the data's own picture nearest to what it is.
        ("Torch", "0x41001B18"),
        ("Staff", "0x41001A9C"), ("Quarterstaff", "0x41001A9C"), ("Bladestaff", "0x41001A9C"), ("Swordstaff", "0x41001A9C"),
        ("Scimitarstaff", "0x41001A9C"), ("Stave", "0x41001A9C"), ("Blowgun", "0x41001A9C"),
        ("Scepter", "0x41005587"), ("Wand", "0x41005586"), ("Focus", "0x41003642"), ("Spiritseeker", "0x41005585"),
        ("Javelin", "0x41000762"), ("Spear", "0x41000762"), ("Harpoon", "0x41000762"), ("Skewer", "0x41000762"), ("Fork", "0x41000762"),
        ("Scythe", "0x41001B30"), ("Executioner", "0x41001B30"), ("Shredder", "0x41001B30"), ("Ravager", "0x41001B30"),
        ("Greatsword", "0x41004430"), ("Forksword", "0x41004430"), ("Talwar", "0x41004430"), ("Hammerblade", "0x41004430"),
        ("Slasher", "0x41004430"), ("Weapon", "0x41004430"),
        ("Claw", "0x41005337"), ("Clawblade", "0x41005337"), ("Handblade", "0x41005337"), ("Bladefist", "0x41005337"), ("Rakeblade", "0x41005337"),
        ("Crusher", "0x41000740"), ("Maul", "0x41000740"), ("Cudgel", "0x41000740"), ("Star", "0x41000740"), ("Rope", "0x41000740"),
        ("Stonebones", "0x41001A9D"), ("Chuck", "0x41004312"), ("Boulder", "0x41004312"), ("Stone", "0x41004312"),
        ("Nest", "0x41001AA1"),
        ("Lute", "0x41000789"), ("Bass", "0x41000789"), ("Clarinet", "0x41000789"), ("Panpipes", "0x41000789"), ("Drum", "0x41000789"), ("Buadren", "0x41000789"),
        ("Wrench", "0x41001B15"), ("Glass", "0x4100534E"), ("Mote", "0x4100430E"),
        ("Shirt", "0x410005B8"), ("Toga", "0x410005B8"), ("Sash", "0x410005B8"), ("Pants", "0x41000682"),
        ("Quiver", "0x41000828"), ("Buckler", "0x410009C6"), ("Targe", "0x410009C6"),
    ];

    /// <summary>
    /// Kingsland's own items drawn on a stand-in (quest tokens and trophies, made on the Runic Talisman) by what their name says they
    /// are (1.0.1): the data's own pictures of creature parts, writings, charms and gems. After <see cref="LentIcons"/>, so a
    /// "Fang Cesta" stays a cesta.
    /// </summary>
    private static readonly (string Word, string Icon)[] TokenIcons =
    [
        ("Mandible", "0x41005340"), ("Pincer", "0x41005340"), ("Meat", "0x41001AAE"), ("Flesh", "0x41001AAE"), ("Leg", "0x41001AAE"),
        ("Rubbing", "0x4100534A"), ("Scroll", "0x4100534A"), ("Note", "0x4100534A"), ("Letter", "0x4100534A"), ("Page", "0x4100534A"),
        ("Map", "0x4100534A"), ("Directive", "0x41005349"), ("Writ", "0x41005349"), ("Doctrine", "0x4100534B"),
        ("Tooth", "0x41001B1A"), ("Teeth", "0x41001B1A"), ("Fang", "0x41001B1A"), ("Tusk", "0x41001AAF"), ("Talon", "0x41005337"),
        ("Horn", "0x4100533F"), ("Antler", "0x4100533F"), ("Eye", "0x41001AAB"), ("Heart", "0x41001B19"), ("Scale", "0x41005339"),
        ("Wing", "0x41001AA3"), ("Bone", "0x41001A9D"), ("Skull", "0x41001A9D"), ("Skin", "0x41001AA0"), ("Hide", "0x41001AA0"),
        ("Pelt", "0x41001AA0"), ("Fur", "0x41001AA0"), ("Hair", "0x4100533E"), ("Beard", "0x41001B18"), ("Mane", "0x4100533E"),
        ("Blood", "0x41005336"), ("Ichor", "0x41005350"), ("Gland", "0x41001A9F"), ("Venom", "0x41001AA9"), ("Poison", "0x41001AA9"),
        ("Egg", "0x41001A96"), ("Shell", "0x41005341"), ("Carapace", "0x41001AA1"), ("Fin", "0x41001AA4"), ("Sap", "0x41001AAC"),
        ("Tail", "0x41001AAA"), ("Stinger", "0x41001AA2"), ("Head", "0x4100532E"), ("Charm", "0x41001A95"), ("Amulet", "0x41001A95"),
        ("Medallion", "0x4100534D"), ("Key", "0x410021ED"), ("Crystal", "0x41002B65"), ("Gem", "0x41005354"), ("Gemstone", "0x41004308"),
        ("Emerald", "0x41005354"), ("Opal", "0x4100534E"), ("Ruby", "0x4100558B"), ("Topaz", "0x4100558C"), ("Amethyst", "0x41005589"),
        ("Idol", "0x41001A97"), ("Statue", "0x41001A97"), ("Figurine", "0x41001A97"), ("Seal", "0x41005584"), ("Jar", "0x41001A99"),
        ("Bottle", "0x41004414"), ("Orb", "0x41003642"), ("Ore", "0x41004309"), ("Iron", "0x41004309"), ("Silver", "0x4100430A"),
        ("Wood", "0x4100430B"), ("Log", "0x4100430B"), ("Obsidian", "0x41004311"), ("Rock", "0x41004312"), ("Food", "0x41003FF6"),
        ("Badge", "0x4100534D"), ("Tag", "0x4100534D"), ("Trinket", "0x41001A95"), ("Totem", "0x41001A97"), ("Fetish", "0x41001A97"),
        ("Doll", "0x41001A97"), ("Relic", "0x41001A97"), ("Orders", "0x4100534A"), ("Notebook", "0x4100534A"), ("Femur", "0x41001A9D"),
        ("Jawbone", "0x41001A9D"), ("Remains", "0x41001A9D"), ("Oil", "0x41004414"), ("Antidote", "0x41004414"), ("Essence", "0x4100430C"),
        ("Feather", "0x41001AA3"), ("Spike", "0x41001AA2"), ("Tendon", "0x41001AAE"), ("Heartblood", "0x41005336"), ("Honeycomb", "0x41001AA1"),
        ("Fragment", "0x41004311"), ("Shard", "0x41004311"), ("Pipes", "0x41000789"),
    ];

    /// <summary>The lent pictures the installed data has (KnownIcon), in matching order: set by <see cref="ActivateItemIcons"/>.</summary>
    private (string Word, uint Icon)[] _namedIcons = [];

    /// <summary>
    /// The picture for an item by a word of its name (whole word, any position; a plural matches its singular), or 0 for none: the
    /// weapons, tools, armour and clothes first, then creature parts, writings and charms (<paramref name="tokens"/>).
    /// </summary>
    internal uint NamedIcon(string name, bool tokens = true)
    {
        var words = name.Split([' ', '-', '\''], StringSplitOptions.RemoveEmptyEntries);
        bool Has(string word) => words.Any(w => w.Equals(word, StringComparison.OrdinalIgnoreCase) ||
            w.Length > word.Length && w.StartsWith(word, StringComparison.OrdinalIgnoreCase) && w[word.Length..].ToLowerInvariant() is "s" or "es");
        foreach (var (word, icon) in _namedIcons)
            if ((tokens || LentIcons.Any(l => l.Word == word)) && Has(word)) return icon;
        return 0;
    }

    /// <summary>At start-up, after the armoury: the lent pictures for what still draws the question mark. Returns how many.</summary>
    private int ActivateItemIcons()
    {
        if (_world is null) return 0;
        _namedIcons = LentIcons.Concat(TokenIcons).Select(l => (l.Word, Icon: KnownIcon(l.Icon))).Where(l => l.Icon != 0).ToArray();
        var missing = LentIcons.Concat(TokenIcons).Where(l => KnownIcon(l.Icon) == 0).Select(l => l.Word).ToList();
        if (missing.Count > 0) Log.Warn($"Item icons: no installed picture for {string.Join(", ", missing)}; those words are not lent one.");
        // Any item still drawing the question mark (or nothing) when it is sent takes a picture by its own name (Script2002.IconOf).
        Script2002.IconByName = name => NamedIcon(name);
        var changed = 0;
        foreach (var template in _world.Population.ItemTemplates.Values)
        {
            if (template.Icon != QuestionMarkIcon) continue;
            if (NamedIcon(template.Name, tokens: false) is var icon and not 0)
            {
                template.Icon = icon; changed++;
                if (template.Authored) _ownIcons[template.Name] = icon; // kept at login for Kingsland's own (InventoryGameplay.HydrateItems)
            }
        }
        var left = _world.Population.ItemTemplates.Values.Count(t => t.Icon == QuestionMarkIcon);
        Log.Info($"Item icons: {changed} definition(s) that drew the game's question mark are lent a picture of their kind (tools, weapons, vessels, " +
                 $"rings, shields, armour, clothes, staves, scepters, instruments); {left} still draw it (world objects: signs, shrines, town markers).");
        return changed;
    }
}
