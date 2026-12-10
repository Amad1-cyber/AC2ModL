// SPDX-License-Identifier: AGPL-3.0-only
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// The script class an item's entity record names (portal.dat, 0x47…: an EntityDesc whose data word is either the class itself, a
/// small number, or the data id of a parent record that names it). AC2RE's own world sends it as the weenie description's package
/// (<c>worldObject.packageType = entityDef.packageType</c>, then <c>MyPackageID</c> in the CreateObject), so that the Legions
/// game builds the object as that class. The 2002 game resolved the class from the entity alone.
/// </summary>
internal static class ItemPackages
{
    private static DatReader? _portal;
    private static readonly Dictionary<uint, uint> Cache = new();
    private static readonly object Gate = new();

    /// <summary>Opens the world's portal.dat for the lookups (kept open: it is read only).</summary>
    public static void Use(string gameDirectory)
    {
        lock (Gate)
        {
            _portal?.Dispose();
            _portal = new DatReader(Path.Combine(gameDirectory, "portal.dat"));
            Cache.Clear();
            Weenies.Clear();
        }
    }

    private static readonly Dictionary<uint, WeenieDesc?> Weenies = new();

    /// <summary>
    /// The item's base weenie description from portal.dat (0x81…, the record at the entity's number): the bitfield, value, the PK flags and
    /// the physics, movement and placement types that AC2RE's world sends in every CreateObject (null when the record is not there).
    /// </summary>
    public static WeenieDesc? BaseWeenie(uint entity)
    {
        lock (Gate)
        {
            if (_portal is null || entity < 0x47000000 || entity > 0x47FFFFFF) return null;
            if (Weenies.TryGetValue(entity, out var known)) return known;
            var did = new DataId(0x81000000 + entity - 0x47000000);
            WeenieDesc? weenie = null;
            try { if (_portal.contains(did)) weenie = new CBaseQualities(_portal.getFileReader(did)).weenieDesc; }
            catch (Exception) { weenie = null; }
            return Weenies[entity] = weenie;
        }
    }

    /// <summary>The package of an entity's class (0 when the record names none).</summary>
    public static uint Of(uint entity)
    {
        lock (Gate)
        {
            if (_portal is null || entity == 0) return 0;
            if (Cache.TryGetValue(entity, out var known)) return known;
            var package = 0u;
            for (var at = entity; at != 0 && package == 0; )
            {
                var word = NpcClasses.ClassOf(_portal, at);
                if (word == 0) break;
                if (word < 0x40000000) package = word; else at = word; // a parent record, followed until a class is named
                if (at == entity) break;
            }
            return Cache[entity] = package;
        }
    }
}
