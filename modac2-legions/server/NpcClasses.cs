// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// Which installed NPC definitions the 2002 game can run, decided from its own script library (portal.dat 0x56000005). An NPC
/// definition's entity record (0x47…, an EntityDesc: <c>[flags][id if 1][kind if 2][runtime id ×2 if 4][class if 8]</c>) names
/// the script class the game instantiates for it. Of the 132 NPC-type definitions in the 2002 data, 124 have a finished
/// immobile NPC class (its constructor calls <c>NPCImmobileTemplate</c>: teaching stones, kingdom stones, statues, altars,
/// shrines, obelisks, idols, spirits, named characters); four have the moving NPC template (Tame Darkenfowl, Mimbu
/// Flocktender and the developers' "My First NPC" and "My First Vendor"); three "Amethyst Obelisk" definitions have classes that
/// are not NPC classes at all (ThornlingWorrier, ThornlingCrippler, TyrantCloud); one is the unnamed abstract
/// TeachingStoneTemplate. The game crashed on 0.4.20 (an access violation in its script function lookup, 14 s after drawing a
/// scene beside Arwic) when such objects stood in view: a script called a method their class does not have. Only finished
/// immobile classes are placed, and reconstructed NPCs use one.
/// </summary>
internal sealed class NpcClasses
{
    private readonly Dictionary<uint, string> _names = new();
    private readonly HashSet<uint> _immobile = new(), _mobile = new();

    public static NpcClasses Load(DatReader portal)
    {
        var classes = new NpcClasses();
        using var reader = portal.getFileReader(new DataId(0x56000005));
        var lib = new WLib(reader, SectionType.Opcode, SectionType.VTable);
        var vt = lib.byteStream.vTable;
        var code = lib.byteStream.opcodeStream.opcodeBytes;
        foreach (var (name, type) in vt.packageNameToType) classes._names.TryAdd((uint)type, name);
        uint Package(string name) => vt.packageNameToType.TryGetValue(name, out var t) ? (uint)t : uint.MaxValue;
        var immobile = Package("NPCImmobileTemplate"); var mobile = Package("NPCTemplate");
        var starts = vt.vTable.SelectMany(t => t).Where(o => o > 0 && o < code.Length).Distinct().OrderBy(o => o).ToArray();
        foreach (var package in classes._names.Keys)
        {
            if (package >= vt.funcMapper.Count || vt.funcMapper[(int)package].Count == 0) continue;
            var location = vt.funcMapper[(int)package][0];
            if (location.packageNum >= vt.vTable.Count || location.funcNum >= vt.vTable[location.packageNum].Count) continue;
            var start = vt.vTable[location.packageNum][location.funcNum];
            if (start == 0 || start >= code.Length) continue;
            var index = Array.BinarySearch(starts, start);
            var end = index >= 0 && index + 1 < starts.Length ? starts[index + 1] : (uint)code.Length;
            // The constructor chain calls each base class's initialiser by id: 0x8000_0000 | package << 16 | function.
            for (var at = (int)start; at + 4 <= end; at += 4)
            {
                var word = BitConverter.ToUInt32(code, at);
                if ((word & 0x80000000) == 0) continue;
                var called = (word >> 16) & 0x7FFF;
                if (called == immobile) { classes._immobile.Add(package); break; }
                if (called == mobile) { classes._mobile.Add(package); break; }
            }
        }
        return classes;
    }

    /// <summary>The script class an entity record names (0 when it names none).</summary>
    public static uint ClassOf(DatReader portal, uint entity)
    {
        if (!portal.contains(new DataId(entity))) return 0;
        var bytes = portal.readFileBytes(new DataId(entity));
        uint Word(int i) => i * 4 + 4 <= bytes.Length ? BitConverter.ToUInt32(bytes, i * 4) : 0;
        var flags = Word(0); var at = 1;
        if ((flags & 1) != 0) at++;
        if ((flags & 2) != 0) at++;
        if ((flags & 4) != 0) at += 2;
        return (flags & 8) != 0 ? Word(at) : 0;
    }

    /// <summary>
    /// The script package of an entity's class. In the 2002 data the record's class word is the package number itself; in the Legions data it is
    /// the id of a template record (0x47...) whose own class word names the package, or another template (a Cutter Beetle names 0x47001B41, whose
    /// word is 0x1169, MonsterTemplate). Followed until a package number is found; 0 when the chain names none. (Reading the Legions word as a package
    /// number made 811 of 905 kinds of object look as if the game could not run them, and withheld 793 NPC definitions.)
    /// </summary>
    public static uint PackageOf(DatReader portal, uint entity)
    {
        var at = entity;
        for (var depth = 0; depth < 16; depth++)
        {
            var word = ClassOf(portal, at);
            if (word == 0) return 0;
            if (word < 0x40000000) return word;
            if (word == at) return 0;
            at = word;
        }
        return 0;
    }

    /// <summary>Null when the game can run this NPC definition; otherwise why it is withheld.</summary>
    public string? Verdict(DatReader portal, uint entity)
    {
        var package = PackageOf(portal, entity);
        if (package == 0 || !_names.TryGetValue(package, out var name)) return "its class is not in the script library";
        // The Legions data names the generic templates themselves for its stationary objects (the obelisks and stones are NPCImmobileTemplate, the
        // tombs NPCInanimateTemplate): there they are the classes, not abstract bases as in the 2002 data.
        if (name is "NPCImmobileTemplate" or "NPCInanimateTemplate") return null;
        if (name.EndsWith("Template", StringComparison.Ordinal)) return $"its class is the abstract {name}";
        if (_immobile.Contains(package)) return null;
        if (_mobile.Contains(package)) return $"its class {name} is a moving NPC class, kept out until one is seen working in the game";
        return $"its class {name} is not an NPC class";
    }
}

/// <summary>
/// The audit of every kind of object the server places (1 December 2026, the +0x3F72D crash beside the communal forges): the game's
/// script engine calls methods of an object's script class as soon as it stands in view, and an object whose class the script library
/// does not have (the 2002 data's "Test Forge", entity 0x4700132C, names class 0xDB, which is not in the library) crashes it, as the
/// NPC classes of 0.4.20 did. This lists the entities in the world whose record is in the 2002 data but names no class, a class the
/// library lacks, or one with no functions. An entity that is not in the 2002 data at all is another matter (the game asks for its
/// record) and is not listed here.
/// </summary>
internal static class ScriptClassAudit
{
    /// <summary>The entities (of those given) the game's script library cannot run, each with the reason.</summary>
    public static List<(uint Entity, string Why)> Unrunnable(DatReader portal, IEnumerable<uint> entities)
    {
        using var reader = portal.getFileReader(new DataId(0x56000005));
        var lib = new WLib(reader, SectionType.VTable);
        var vt = lib.byteStream.vTable;
        var names = new Dictionary<uint, string>();
        foreach (var (name, type) in vt.packageNameToType) names.TryAdd((uint)type, name);
        var result = new List<(uint, string)>();
        foreach (var entity in entities.Distinct().OrderBy(e => e))
        {
            if (!portal.contains(new DataId(entity))) continue; // not in the 2002 data: the game asks for its record
            var package = NpcClasses.PackageOf(portal, entity);
            if (package == 0) { result.Add((entity, "its record names no script class")); continue; }
            if (!names.TryGetValue(package, out var name)) { result.Add((entity, $"its class 0x{package:X} is not in the script library")); continue; }
            if (package >= vt.funcMapper.Count || vt.funcMapper[(int)package].Count == 0) result.Add((entity, $"its class {name} has no functions"));
        }
        return result;
    }
}
