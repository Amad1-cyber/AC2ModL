// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>
/// Double-click the attuned <see cref="SalvagingKitName"/>, then click a piece of equipment in the pack to recover materials.
/// The kit can be used repeatedly. <c>@salvage [NAME]</c> previews a target and asks for confirmation when used from chat.
/// </summary>
internal sealed partial class GameServer
{
    internal const string SalvagingKitName = "Salvaging Kit";
    private const float SalvageConfirmSeconds = 10;
    /// <summary>How long a double-clicked kit waits for its item (build 219): until then a kit stayed ready however long ago it was
    /// double-clicked, and the next pack item clicked, even minutes later to wield or examine it, was salvaged (your "items/weapons destroy
    /// and dont appear back in the inventory", 5 December).</summary>
    private const float SalvageArmSeconds = 20;
    private const string SalvagingKitWords = "Double-click this kit, then click a weapon, armour piece, shield or jewel in your pack to salvage it. " +
                                             "The kit never wears out. Say @salvage to preview an item's materials.";

    internal static bool IsSalvagingKit(SavedItem item) => item.Authored && item.Name == SalvagingKitName;

    /// <summary>The kit's picture: the game's own pick and wrench (the tools' lent icon, ItemIcons.cs), else the talisman's.</summary>
    private uint KitIcon(SavedItem basis) => KnownIcon("0x41001B15") is var icon and not 0 ? icon : basis.Icon;

    /// <summary>A Salvaging Kit for this character's pack, attuned, drawn as the manual is (on the Runic Talisman's definition).</summary>
    private SavedItem? NewSalvagingKit(SavedCharacter character) =>
        _world?.Population.Glyphs.Template is { } basis
            ? new SavedItem { Id = NextCharacterItemId(character), Entity = VaultGlyphs.GlyphEntity, Visual = basis.Visual, Name = SalvagingKitName,
                              Icon = KitIcon(basis), Authored = true, Bonded = true, Quantity = 1,
                              Text = SalvagingKitWords }
            : null;

    /// <summary>Every character gets its kit once (at the entry), as the manual; not with the replays' classic start, whose checks count the pack.</summary>
    private void GiveSalvagingKitOnce(SavedCharacter character)
    {
        if (character.SalvageKitGiven || StartingRoll.Classic) return;
        if (character.Items.Any(IsSalvagingKit)) { character.SalvageKitGiven = true; return; }
        if (character.Items.Count(i => i.Equipped == 0) >= Backpack.Capacity) return;
        if (NewSalvagingKit(character) is not { } kit) return;
        character.Items.Add(kit);
        character.SalvageKitGiven = true;
        Log.Info($"{character.Name} is given a Salvaging Kit.");
    }

    private bool SelectSalvageTarget(Connection client, ulong id)
    {
        if (client.Playing is not { } character || character.Items.FirstOrDefault(i => i.Id == id) is not { } item || IsSalvagingKit(item))
            return false;
        client.SalvagePick = id;
        if (client.ArmedSalvagingKit == 0) return false;
        var kit = client.ArmedSalvagingKit;
        client.ArmedSalvagingKit = 0;
        if (Elapsed > client.ArmedSalvagingUntil)
        {
            client.Send(Script2002.Chat($"Your Salvaging Kit was put away, so {item.Name} was left as it is. Double-click the kit, then click the item within {SalvageArmSeconds:0} seconds.", 8));
            return false;
        }
        if (character.Health == 0 || !character.Items.Any(i => i.Id == kit && IsSalvagingKit(i))) return false;
        return SalvageItem(client, character, item);
    }

    /// <summary>Why an item cannot be salvaged, or null when it can.</summary>
    private static string? SalvageRefusal(SavedItem item) =>
        item.Equipped != 0 ? $"Take off your {item.Name} first: only what is in your pack can be salvaged." :
        item.Bonded ? $"Your {item.Name} is attuned to you and cannot be salvaged." :
        item.Quest != 0 || IsManual(item) || IsDeathSigil(item) || IsSalvagingKit(item) || VaultGlyphs.IsGlyph(item) ? $"{item.Name} cannot be salvaged." :
        item.CraftTrait != 0 ? $"{item.Name} is a crafting material already." :
        item.Implement == 0 && (item.Mask & 0x7FFu) == 0 && !IsShield(item) ? $"Only weapons, armour, shields and jewels can be salvaged ({item.Name} is none)." :
        null;

    /// <summary>What an item gives back: the forge's materials and how many of each (empty when none of the installed materials fits).</summary>
    internal List<(SavedItem Material, uint Amount)> SalvageYield(SavedItem item)
    {
        var yield = new List<(SavedItem, uint)>();
        if (_world is null) return yield;
        var catalog = _world.Population.Crafting;
        SavedItem? Material(params string[] names) => names.Select(n => catalog.Materials.Values.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(m => m is not null);
        void Add(SavedItem? material, uint amount)
        {
            if (material is null || amount == 0) return;
            var at = yield.FindIndex(y => y.Item1.Entity == material.Entity && y.Item1.Name == material.Name);
            if (at >= 0) yield[at] = (yield[at].Item1, yield[at].Item2 + amount); else yield.Add((material, amount));
        }
        var name = item.Name;
        bool Says(params string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
        // What it is made of: the armoury's own material, else its name's, else its kind's (a weapon of metal, a staff or bow of wood).
        var armoury = ArmouryOf(item);
        var made = armoury?.Material is { Length: > 0 } metal ? MODAC2.WorldCraft.ArmouryCatalog.BaseMetal(metal)
            : Says("Gold", "Golden") ? "Gold" : Says("Silver") ? "Silver" : Says("Copper", "Bronze") ? "Copper"
            : Says("Crystal", "Glass") ? "Crystal" : Says("Obsidian", "Bone", "Skull", "Spine", "Fang", "Horn") ? "Bone"
            : Says("Dark", "Shadow", "Darkfoe", "Malok") ? "Dark"
            : Says("Wood", "Wooden", "Staff", "Stave", "Bow", "Wand", "Club", "Drum", "Stump", "Root", "Branch", "Reed", "Lute", "Totem",
                   "Leather", "Hide", "Cloth", "Cotton", "Silk", "Quilted", "Padded", "Robe", "Tunic", "Jacket", "Gambeson", "Hoodie", "Sash", "Moccasins", "Sandals")
                ? "Wood"
            : "Iron";
        var main = made switch
        {
            "Gold" => Material("Pyreal Mote"), "Silver" => Material("Silver"), "Copper" => Material("Stone"), "Crystal" => Material("Crystal"),
            "Bone" => Material("Obsidian"), "Dark" => Material("Dark Metal", "Iron"), "Wood" or "Cloth" or "Cotton" or "Silk" or "Leather" => Material("Wood"),
            _ => Material("Iron"),
        };
        // How much: a body piece more than a small one, a weapon or shield between; and more for its grade and crafted quality.
        var slots = item.Mask & 0x7FFu;
        uint basis = item.Implement != 0 || IsShield(item) ? 2u : (slots & 0x0Au) != 0 ? 3u : (slots & 0x700u) != 0 ? 1u : 2u;
        Add(main, Math.Min(8u, basis + (uint)Math.Max(0, item.GradeBonus)));
        // Its finer parts: a high-grade wooden piece gives elariwood too; an element its reagent; a treasure property a gemstone; a jewel silver
        // and a gemstone; an ancient piece a relic mote.
        if (made == "Wood" && item.GradeBonus >= 3) Add(Material("Elariwood"), 1);
        if (armoury is { Element: not MODAC2.WorldCraft.ArmouryElement.None } || Says("Flaming", "Fire", "Frost", "Ice", "Lightning", "Shock", "Acid", "Poison", "Venom"))
        {
            var element = armoury?.Element ?? MODAC2.WorldCraft.ArmouryElement.None;
            Add(element == MODAC2.WorldCraft.ArmouryElement.Fire || Says("Flaming", "Fire") ? Material("Brimstone")
                : element == MODAC2.WorldCraft.ArmouryElement.Frost || Says("Frost", "Ice") ? Material("Crystal")
                : element == MODAC2.WorldCraft.ArmouryElement.Lightning || Says("Lightning", "Shock") ? Material("Energy Lattice")
                : element == MODAC2.WorldCraft.ArmouryElement.Acid || Says("Acid") ? Material("Acid Vial")
                : Material("Obsidian"), 1);
        }
        if (item.Property is not null) Add(Material("Gemstone"), 1);
        if ((slots & 0x700u) != 0 && item.Implement == 0) { Add(Material("Silver"), 1); Add(Material("Gemstone"), 1); }
        if (Says("Golden Age", "of the Ancients", "Sun's Blaze", "Relic")) Add(Material("Relic Mote"), 1);
        return yield;
    }

    private static string YieldWords(List<(SavedItem Material, uint Amount)> yield) =>
        string.Join(", ", yield.Select(y => $"{y.Amount} {y.Material.Name}"));

    private void UseSalvagingKit(Connection client, SavedCharacter character, SavedItem kit, ulong target)
    {
        client.SalvageConfirm = 0;
        if (target != 0)
        {
            client.ArmedSalvagingKit = 0;
            if (character.Items.FirstOrDefault(i => i.Id == target) is { } item) SalvageItem(client, character, item);
            else client.Send(Script2002.Chat("Click an item in your own pack to salvage it.", 8));
            return;
        }
        if (client.ArmedSalvagingKit == kit.Id)
        {
            client.ArmedSalvagingKit = 0;
            client.Send(Script2002.Chat("Salvaging cancelled.", 8));
            return;
        }
        client.ArmedSalvagingKit = kit.Id;
        client.ArmedSalvagingUntil = Elapsed + SalvageArmSeconds;
        client.Send(Script2002.Chat($"Within {SalvageArmSeconds:0} seconds, click a weapon, armour piece, shield or jewel in your pack to salvage it. Double-click the kit again to cancel.", 8));
    }

    private bool SalvageItem(Connection client, SavedCharacter character, SavedItem item, bool confirm = false)
    {
        if (SalvageRefusal(item) is { } why) { client.Send(Script2002.Chat(why, 8)); return false; }
        var yield = SalvageYield(item);
        if (yield.Count == 0) { client.Send(Script2002.Chat($"{item.Name} gives back nothing this world's forges use.", 8)); return false; }
        if (confirm && (client.SalvageConfirm != item.Id || Elapsed > client.SalvageConfirmUntil))
        {
            client.SalvageConfirm = item.Id; client.SalvageConfirmUntil = Elapsed + SalvageConfirmSeconds;
            client.Send(Script2002.Chat($"Salvaging {item.Name} gives {YieldWords(yield)}. Say @salvage again within " +
                                        $"{SalvageConfirmSeconds:0} seconds to salvage it.", 8));
            return false;
        }
        var room = Backpack.Capacity - character.Items.Count(i => i.Equipped == 0) + 1; // the piece's own place frees up
        var newStacks = yield.Count(y => MaterialStack(character.Items, y.Material, y.Amount) is null);
        if (newStacks > room) { client.Send(Script2002.Chat("Your pack is too full for the materials: make room first.", 8)); return false; }
        client.SalvageConfirm = 0;
        if (client.SalvagePick == item.Id) client.SalvagePick = 0;
        character.Items.Remove(item);
        client.Send(Script2002.ItemRemoved(item.Id));
        client.Send(DestroyObject(item.Id, item.InstanceFor(character)));
        var given = new List<string>();
        foreach (var (material, amount) in yield)
            if (AddMaterial(client, character, material.CraftTrait, amount) is { } stack) given.Add($"{amount} {material.Name}");
        _characters.Save();
        client.Send(Script2002.Initialize(character));
        client.Send(Script2002.Chat($"You salvage {item.Name} into {string.Join(", ", given)}.", 8));
        Log.Info($"{character.Name} salvaged {item.Name} into {string.Join(", ", given)}.");
        return true;
    }

    /// <summary>@salvage [NAME]: the selected pack item (or one by name): its yield, and the salvage when said again.</summary>
    private bool HandleSalvageCommand(Connection client, string text)
    {
        var command = text.Trim();
        if (client.Playing is not { } character ||
            !(command.Equals("@salvage", StringComparison.OrdinalIgnoreCase) || command.StartsWith("@salvage ", StringComparison.OrdinalIgnoreCase))) return false;
        if (character.Health == 0) { client.Send(Script2002.Chat("You must be alive to salvage an item.", 8)); return true; }
        client.ArmedSalvagingKit = 0;
        var word = command.Length > 8 ? command[9..].Trim() : "";
        SavedItem? named = null;
        if (word.Length > 0)
        {
            named = character.Items.Where(i => i.Equipped == 0 && SalvageRefusal(i) is null)
                .FirstOrDefault(i => i.Name.Equals(word, StringComparison.OrdinalIgnoreCase)) ??
                character.Items.Where(i => i.Equipped == 0 && SalvageRefusal(i) is null).FirstOrDefault(i => i.Name.Contains(word, StringComparison.OrdinalIgnoreCase));
            if (named is null) { client.Send(Script2002.Chat($"No weapon, armour, shield or jewel in your pack can be salvaged by the name '{word}'.", 8)); return true; }
            client.SalvagePick = named.Id;
        }
        if (!character.Items.Any(IsSalvagingKit) && character.Items.Count(i => i.Equipped == 0) < Backpack.Capacity && NewSalvagingKit(character) is { } kit)
        {
            character.Items.Add(kit);
            character.SalvageKitGiven = true;
            _characters.Save();
            client.Send(Script2002.Item(character, kit));
            client.Send(Script2002.Initialize(character));
        }
        var item = named ?? character.Items.FirstOrDefault(i => i.Id == client.SalvagePick);
        if (item is null) client.Send(Script2002.Chat("Select an item in your pack or say @salvage NAME to preview its materials.", 8));
        else SalvageItem(client, character, item, confirm: true);
        return true;
    }
}
