namespace MODAC2.Server;

internal sealed partial class GameServer
{
    /// <summary>The body slots armour is worn in: head, chest, back, legs, feet, hands (not the hands' weapons, rings or neck).</summary>
    private const uint BodyArmourSlots = 0x3F;

    private ArmourRule? _armour;

    /// <summary>Kingsland's armour rule (content/combat.json), read the first time it is needed.</summary>
    private ArmourRule Armour => _armour ??= LoadArmour();

    private static ArmourRule LoadArmour()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "content", "combat.json");
        if (!File.Exists(path)) { Log.Info("Armour: no content/combat.json, so the built-in table is used."); return new ArmourRule(); }
        try
        {
            var rule = ArmourRule.Parse(File.ReadAllText(path), out var problem);
            if (problem is not null) Log.Warn($"Armour: content/combat.json: {problem} (the rest is used).");
            Log.Info($"Armour: {rule.ByName.Count} words in content/combat.json, default {rule.Default}; a blow does damage x 100 / (100 + armour).");
            return rule;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Armour: could not read content/combat.json ({ex.Message}); the built-in table is used.");
            return new ArmourRule();
        }
    }

    /// <summary>The rings and the neck (jewelry): no armour of their own; a treasure's grade still counts (Kingsland's rule).</summary>
    private const uint JewelrySlots = 0x700;

    /// <summary>
    /// The armour of everything the character wears on the body, of a shield carried in the off hand, and the treasure grade of
    /// the jewelry worn (since 0.4.34 a graded ring or amulet adds its grade, the first effect jewelry has); in GM mode
    /// <see cref="GameMasterRules.ArmourBonus"/> more.
    /// </summary>
    private int ArmourOf(SavedCharacter character) => (int)(SkillEffect.Factor(character.Effects, SkillEffect.ArmorLevel, 0.25, 4) * // Tattercoat (build 172)
        SkillEffect.Modify(character.Effects, 0x40125,
        character.Items.Where(item => (item.Equipped & BodyArmourSlots) != 0).Sum(BodyArmourValue) +
        character.Items.Where(item => item.Equipped == 0x80).Sum(item => ShieldValue(item) ?? 0) +
        character.Items.Where(item => (item.Equipped & JewelrySlots) != 0).Sum(item => Math.Clamp(item.LootGrade, 0, TreasureCatalog.MaximumGrade)))) +
        (character.GameMaster ? GameMasterRules.ArmourBonus : 0);

    /// <summary>A shield's armour (null: not a shield): its kind's by Kingsland's rule or its own (the armoury's knight shields, 8),
    /// with its grade, crafted quality and metal (copper +2 to gold +6, 0.4.77).</summary>
    internal int? ShieldValue(SavedItem item) =>
        Armour.ShieldOf(item.Name) is { } value ? EnhancedArmour(item, item.ArmourOverride >= 0 ? item.ArmourOverride : value) : null;

    private int BodyArmourValue(SavedItem item) =>
        EnhancedArmour(item, item.ArmourOverride >= 0 ? item.ArmourOverride : Armour.Of(item.Name));

    private static int EnhancedArmour(SavedItem item, int armour) =>
        (int)Math.Round((armour + item.Bonus) * (1 + item.ItemBonus(0x40262) / 100));

    /// <summary>Multiplier to damage taken by a creature afflicted with a <c>NaturalArmor</c> (0x40125) curse or buff (at most 2x).</summary>
    internal static double CreatureVulnerabilityFactor(IEnumerable<ActiveEffect> effects) =>
        SkillEffect.VulnerabilityFactor(effects);
}
