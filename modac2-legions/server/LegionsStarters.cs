// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>The Legions character-creation matrix's starting skills (CharGenMatrix.startingSkillsTable in the Legions portal.dat), by species:
/// every skill a new character holds, with the level it starts at. Generated from the installed game data.</summary>
internal static class LegionsStarters
{
    /// <summary>The three techniques a new character's quickslot bar starts with (the level-0 skills that are not Lifestone Recall).</summary>
    internal static uint[] Techniques(SpeciesType species) => species switch
    {
        SpeciesType.Lugian => [358, 416, 273],
        SpeciesType.Human => [176, 207, 96],
        SpeciesType.Tumerok => [716, 790, 672],
        SpeciesType.Drudge => [2112],
        SpeciesType.Empyrean => [1914, 1569, 1513],
        _ => []
    };

    /// <summary>Every starting skill of a species and its starting level.</summary>
    internal static (uint Id, uint Level)[] Skills(SpeciesType species) => species switch
    {
        SpeciesType.Lugian => [(815, 1), (814, 1), (813, 1), (812, 1), (811, 1), (810, 1), (255, 1), (254, 1), (253, 1), (252, 1), (251, 1), (250, 1), (398, 1), (397, 1), (396, 1), (395, 1), (394, 1), (393, 1), (392, 1), (405, 1), (404, 1), (403, 1), (402, 1), (401, 1), (400, 1), (399, 1), (339, 1), (338, 1), (337, 1), (336, 1), (335, 1), (317, 1), (316, 1), (315, 1), (314, 1), (313, 1), (312, 1), (311, 1), (310, 1), (309, 1), (308, 1), (13, 1), (8, 1), (2, 1), (12, 1), (7, 1), (1, 1), (416, 0), (358, 0), (273, 0), (835, 0)],
        SpeciesType.Human => [(833, 1), (832, 1), (831, 1), (1376, 1), (1375, 1), (1374, 1), (1373, 1), (1372, 1), (1371, 1), (955, 1), (954, 1), (953, 1), (806, 1), (805, 1), (804, 1), (976, 1), (975, 1), (974, 1), (973, 1), (972, 1), (203, 1), (202, 1), (201, 1), (200, 1), (199, 1), (198, 1), (197, 1), (196, 1), (195, 1), (194, 1), (986, 1), (985, 1), (984, 1), (126, 1), (125, 1), (124, 1), (123, 1), (122, 1), (67, 1), (66, 1), (65, 1), (64, 1), (63, 1), (62, 1), (13, 1), (8, 1), (2, 1), (12, 1), (7, 1), (1, 1), (207, 0), (176, 0), (96, 0), (835, 0)],
        SpeciesType.Tumerok => [(824, 1), (823, 1), (822, 1), (821, 1), (820, 1), (819, 1), (830, 1), (829, 1), (828, 1), (827, 1), (826, 1), (825, 1), (1404, 1), (1403, 1), (1402, 1), (818, 1), (817, 1), (816, 1), (753, 1), (752, 1), (751, 1), (750, 1), (749, 1), (748, 1), (747, 1), (746, 1), (745, 1), (744, 1), (692, 1), (691, 1), (690, 1), (689, 1), (688, 1), (621, 1), (620, 1), (619, 1), (618, 1), (617, 1), (616, 1), (13, 1), (8, 1), (2, 1), (12, 1), (7, 1), (1, 1), (790, 0), (716, 0), (672, 0), (835, 0)],
        SpeciesType.Drudge => [(2178, 1), (1898, 1), (1897, 1), (13, 1), (8, 1), (2, 1), (12, 1), (7, 1), (1, 1), (2112, 1), (835, 0)],
        SpeciesType.Empyrean => [(1885, 1), (1884, 1), (1883, 1), (1882, 1), (1495, 1), (1494, 1), (1493, 1), (1492, 1), (1491, 1), (1490, 1), (1489, 1), (1488, 1), (1487, 1), (1486, 1), (1485, 1), (1484, 1), (1483, 1), (1482, 1), (1481, 1), (1479, 1), (1478, 1), (1477, 1), (1476, 1), (1475, 1), (1474, 1), (2177, 0), (13, 1), (8, 1), (2, 1), (12, 1), (7, 1), (1, 1), (1914, 0), (1569, 0), (1513, 0), (835, 0)],
        _ => []
    };
}
