namespace MODAC2.WorldCraft;

/// <summary>Native appearance records supplied by the Remastery client for Mijeeko's quest reward.</summary>
public static class HollowCrownAsset
{
    public const uint BaseEntity = 0x470011B8;
    public const string Name = "Hollow Crown";
    public const uint FirstAppearance = 0x2008C100;

    public static uint AppearanceFor(uint bodyKey) => bodyKey switch
    {
        0x1001 => FirstAppearance,
        0x2001 => FirstAppearance + 1,
        0x1002 => FirstAppearance + 2,
        0x2002 => FirstAppearance + 3,
        0x1004 => FirstAppearance + 4,
        0x2004 => FirstAppearance + 5,
        _ => 0
    };
}
