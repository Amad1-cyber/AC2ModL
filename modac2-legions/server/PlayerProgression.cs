// SPDX-License-Identifier: AGPL-3.0-only
// Player level values transcribed from Pyrealium progression/levels.rs.
// The source table identifies Pyreal_DB_Insert_PlayerLevelData.sql and its SHA-256.
namespace MODAC2.Server;

internal sealed record PlayerLevel(uint Number, ulong Experience, uint Health, uint Vigor, uint SkillCredits);

internal static class PlayerProgression
{
    private static readonly PlayerLevel[] Levels =
    [
        new(1, 0, 100, 100, 0),
        new(2, 40, 130, 130, 1),
        new(3, 96, 160, 160, 2),
        new(4, 176, 190, 190, 3),
        new(5, 287, 220, 220, 4),
        new(6, 444, 250, 250, 5),
        new(7, 666, 280, 280, 6),
        new(8, 977, 310, 310, 7),
        new(9, 1416, 340, 340, 8),
        new(10, 2034, 370, 370, 9),
        new(11, 2904, 395, 400, 10),
        new(12, 4129, 420, 430, 11),
        new(13, 5854, 445, 460, 12),
        new(14, 8282, 470, 490, 13),
        new(15, 11701, 495, 520, 14),
        new(16, 16515, 520, 550, 15),
        new(17, 23293, 545, 580, 16),
        new(18, 32836, 570, 610, 17),
        new(19, 46273, 595, 640, 18),
        new(20, 65193, 620, 670, 19),
        new(21, 91831, 640, 700, 20),
        new(22, 129250, 660, 730, 21),
        new(23, 181689, 680, 760, 22),
        new(24, 255050, 700, 790, 23),
        new(25, 357265, 720, 820, 24),
        new(26, 499560, 735, 850, 25),
        new(27, 697094, 750, 880, 26),
        new(28, 970658, 765, 910, 27),
        new(29, 1348615, 780, 940, 28),
        new(30, 1869553, 795, 970, 29),
        new(31, 2585843, 810, 1000, 30),
        new(32, 3568378, 825, 1030, 31),
        new(33, 4912879, 840, 1060, 32),
        new(34, 6748256, 855, 1090, 33),
        new(35, 9248217, 870, 1120, 34),
        new(36, 12643131, 885, 1150, 35),
        new(37, 17244656, 895, 1180, 36),
        new(38, 23465458, 905, 1210, 37),
        new(39, 31854831, 915, 1240, 38),
        new(40, 43141054, 925, 1270, 39),
        new(41, 58287166, 935, 1300, 40),
        new(42, 78563267, 945, 1330, 41),
        new(43, 105639971, 955, 1360, 42),
        new(44, 141733424, 965, 1390, 43),
        new(45, 189637173, 975, 1420, 44),
        new(46, 253166167, 980, 1450, 45),
        new(47, 337164204, 985, 1480, 46),
        new(48, 447949214, 990, 1510, 47),
        new(49, 593697973, 995, 1540, 48),
        new(50, 784964070, 1000, 1600, 49),
        new(51, 1035331390, 1030, 1610, 49),
        new(52, 1394926462, 1060, 1620, 49),
        new(53, 1910096745, 1090, 1630, 49),
        new(54, 2646280232, 1120, 1640, 49),
        new(55, 3695621450, 1150, 1650, 49),
        new(56, 5187522327, 1180, 1660, 49),
        new(57, 7303216799, 1210, 1670, 49),
        new(58, 10295845473, 1240, 1680, 49),
        new(59, 13826019171, 1270, 1690, 49),
        new(60, 17931611183, 1300, 1700, 49),
        new(61, 22694097916, 1330, 1710, 49),
        new(62, 28204295067, 1360, 1720, 49),
        new(63, 34563062579, 1390, 1730, 49),
        new(64, 41882003985, 1420, 1740, 49),
        new(65, 50284148719, 1450, 1750, 49),
        new(66, 59904604439, 1480, 1760, 49),
        new(67, 70891164872, 1510, 1770, 49),
        new(68, 83421634421, 1540, 1780, 49),
        new(69, 97620411696, 1570, 1790, 49),
        new(70, 113726634933, 1600, 1800, 49),
        new(71, 131926667192, 1660, 1810, 49),
        new(72, 152438103547, 1630, 1820, 49),
        new(73, 175492958010, 1660, 1830, 49),
        new(74, 201337449864, 1690, 1840, 49),
        new(75, 230231591756, 1720, 1850, 49),
        new(76, 262448559965, 1750, 1860, 49),
        new(77, 298273828614, 1780, 1870, 49),
        new(78, 338004051546, 1810, 1880, 49),
        new(79, 381945678109, 1840, 1890, 49),
        new(80, 430413292208, 1900, 1900, 49),
        new(81, 483727667716, 1930, 1910, 49),
        new(82, 542213537649, 1960, 1920, 49),
        new(83, 606197079215, 1990, 1930, 49),
        new(84, 676003123201, 2020, 1940, 49),
        new(85, 751952099057, 2050, 1950, 49),
        new(86, 834356737861, 2080, 1960, 49),
        new(87, 923518557047, 2110, 1970, 49),
        new(88, 1019724159949, 2140, 1980, 49),
        new(89, 1123530005480, 2170, 1990, 49),
        new(90, 1235536512808, 2200, 2000, 49),
        new(91, 1356391534215, 2230, 2010, 49),
        new(92, 1486794102312, 2260, 2020, 49),
        new(93, 1627498473291, 2290, 2030, 49),
        new(94, 1779318489575, 2320, 2040, 49),
        new(95, 1943132287147, 2350, 2050, 49),
        new(96, 2119887374726, 2380, 2060, 49),
        new(97, 2310606114225, 2410, 2070, 49),
        new(98, 2516391634144, 2440, 2080, 49),
        new(99, 2738434210136, 2470, 2090, 49),
        new(100, 2978018149631, 2500, 2100, 49),
        new(101, 3236529220347, 2530, 2110, 49),
        new(102, 3515462665650, 2560, 2120, 49),
        new(103, 3816431853131, 2590, 2130, 49),
        new(104, 4141177606423, 2620, 2140, 49),
        new(105, 4491578274226, 2650, 2150, 49),
        new(106, 4869660594785, 2680, 2160, 49),
        new(107, 5277611418668, 2710, 2170, 49),
        new(108, 5717790357638, 2740, 2180, 49),
        new(109, 6192743432787, 2770, 2190, 49),
        new(110, 6705217800871, 2800, 2200, 49),
        new(111, 7258177644036, 2830, 2210, 49),
        new(112, 7854821314809, 2860, 2220, 49),
        new(113, 8498599835574, 2890, 2230, 49),
        new(114, 9193236859479, 2920, 2240, 49),
        new(115, 9942750208274, 2950, 2250, 49),
        new(116, 10751475111622, 2980, 2260, 49),
        new(117, 11624089282335, 3010, 2270, 49),
        new(118, 12565639972535, 3040, 2280, 49),
        new(119, 13581573167259, 3070, 2290, 49),
        new(120, 14677765084368, 3100, 2300, 49),
        new(121, 15860556162929, 3130, 2310, 49),
        new(122, 17136787736695, 3160, 2320, 49),
        new(123, 18513841604789, 3190, 2330, 49),
        new(124, 19999682728462, 3220, 2340, 49),
        new(125, 21602905300906, 3250, 2350, 49),
        new(126, 23332782455672, 3280, 2360, 49),
        new(127, 25199319907536, 3310, 2370, 49),
        new(128, 27213313817126, 3340, 2380, 49),
        new(129, 29389936264326, 3370, 2390, 49),
        new(130, 31731187528870, 3400, 2400, 49),
        new(131, 34261198980545, 3430, 2410, 49),
        new(132, 36991081336904, 3460, 2420, 49),
        new(133, 39936624399414, 3490, 2430, 49),
        new(134, 43114865363863, 3520, 2440, 49),
        new(135, 46544187364503, 3550, 2450, 49),
        new(136, 50244425803194, 3580, 2460, 49),
        new(137, 54236983078541, 3610, 2470, 49),
        new(138, 58544952378640, 3640, 2480, 49),
        new(139, 63193251253448, 3670, 2490, 49),
        new(140, 68208765739366, 3700, 2500, 49),
        new(141, 73620505869670, 3730, 2510, 49),
        new(142, 79459773470270, 3760, 2520, 49),
        new(143, 85760343211316, 3790, 2530, 49),
        new(144, 92558657961905, 3820, 2540, 49),
        new(145, 99894039577791, 3850, 2550, 49),
        new(146, 107808916341331, 3880, 2560, 49),
        new(147, 116349068369192, 3910, 2570, 49),
        new(148, 125563892407253, 3940, 2580, 49),
        new(149, 135506687544321, 3970, 2590, 49),
        new(150, 146234963497218, 4000, 2600, 49),
    ];

    /// <summary>
    /// The engine's own highest level: 50, the 2002 content's highest level (your "level cap the game at level 50", 4 December
    /// 2026, 0.9.0 build 203; it had been the table's last, 150, since your "change level cap back to 150" that morning). Experience
    /// past it is kept; the table's levels 51 to 150 stay for the expansion's data.
    /// </summary>
    public const uint DefaultMaximumLevel = 50;

    /// <summary>How many levels the table has (150): the most a world's rules can allow.</summary>
    public static uint LevelCount => (uint)Levels.Length;

    private static uint _maximumLevel = DefaultMaximumLevel;
    /// <summary>
    /// The highest level a character can reach on this world: <see cref="DefaultMaximumLevel"/> unless the world's rules.json sets
    /// another (ServerRules.cs, 2026-12-10: a host's own server with its own max level), always within the table.
    /// </summary>
    public static uint MaximumLevel
    {
        get => _maximumLevel;
        set => _maximumLevel = Math.Clamp(value, 1u, LevelCount);
    }

    /// <summary>The level this much experience reaches, never past <see cref="MaximumLevel"/>.</summary>
    public static PlayerLevel ForExperience(ulong experience)
    {
        var index = Array.FindLastIndex(Levels, level => level.Experience <= experience);
        return Levels[Math.Clamp(index, 0, (int)MaximumLevel - 1)];
    }

    public static PlayerLevel ForNumber(uint number) => Levels[Math.Clamp((int)number - 1, 0, Levels.Length - 1)];
    /// <summary>A level requirement as the cap lets it be met: a quest, portal, recipe or item that asks for more than
    /// <see cref="MaximumLevel"/> (42 quests from the guides and the world's hunts ask for 51 to 60, written for the later game) asks for
    /// the cap instead, so nothing the world offers is locked for ever at level 50 (4 December 2026, the cap back at 50).</summary>
    public static uint Reachable(uint required) => Math.Min(required, MaximumLevel);

    /// <summary>The maximum level a character can reach (<see cref="MaximumLevel"/>, 50; <c>@maxlevel</c>).</summary>
    public static PlayerLevel Last => Levels[MaximumLevel - 1];
}
