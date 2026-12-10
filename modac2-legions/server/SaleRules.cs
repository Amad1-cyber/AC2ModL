namespace MODAC2.Server;

/// <summary>
/// What a vendor pays for one item (build 174, Kingsland's rule; the shop window and the money bag use the same). The 2002 data's
/// 1,719 quality records hold no item value and no vendor rate (Value, Vendor_BuyMultiplier, Vendor_MinBuyValue and the rest were
/// Turbine's server data); its store records do hold what each vendor asks. So, in order: half what this vendor asks for the same
/// item (as the shop window paid since 0.4.74); else a quarter of the lowest price any vendor of the world asks; else, for gear,
/// 3 and 2 more for each treasure grade (before: 3 for any gear); else 1. Never more than a vendor asks: no buy-and-sell loop.
/// </summary>
internal static class SaleRules
{
    public const uint GearBase = 3, PerGrade = 2;

    public static uint Price(double? ownAsk, double? lowestAsk, bool gear, int lootGrade, int maximumGrade)
    {
        if (ownAsk is { } own && own >= 2 && double.IsFinite(own)) return (uint)Math.Min(uint.MaxValue, Math.Floor(own / 2));
        if (lowestAsk is { } ask && ask >= 1 && double.IsFinite(ask)) return (uint)Math.Min(uint.MaxValue, Math.Max(1, Math.Floor(ask / 4)));
        return gear ? GearBase + PerGrade * (uint)Math.Clamp(lootGrade, 0, maximumGrade) : 1;
    }
}
