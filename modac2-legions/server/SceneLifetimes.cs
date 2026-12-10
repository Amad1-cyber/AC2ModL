using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// A scenery object can leave one viewer's scene while staying alive for everyone else.
/// On return it needs a new lifetime for that viewer, including subsequent physics updates.
/// Reusing the destroyed lifetime leaves the 6330 client with a tombstone instead of an object.
/// </summary>
internal sealed class SceneLifetimes
{
    private sealed class Entry
    {
        public ushort Source, Wire;
        public bool Removed;
    }
    private readonly Dictionary<ulong, Entry> _objects = new();
    public void Track(ulong id) => _objects.TryAdd(id, new Entry());
    public void Clear() => _objects.Clear();
    private static ushort Next(ushort value) => value == ushort.MaxValue ? (ushort)1 : (ushort)(value + 1);

    internal byte[] Rewrite(byte[] packet)
    {
        if (packet.Length < 16 || !_objects.TryGetValue(BitConverter.ToUInt64(packet, 4), out var entry)) return packet;
        var opcode = BitConverter.ToUInt32(packet, 0);
        int at;
        if (opcode == Op.CreateObject)
        {
            using var r = new AC2Reader(new MemoryStream(packet));
            r.ReadUInt32(); r.ReadUInt64(); new VisualDesc(r); r.ReadUInt32();
            at = checked((int)r.BaseStream.Position);
            var source = BitConverter.ToUInt16(packet, at);
            if (entry.Wire == 0) entry.Wire = source == 0 ? (ushort)1 : source;
            else if (entry.Removed || source != entry.Source) entry.Wire = Next(entry.Wire);
            entry.Source = source; entry.Removed = false;
        }
        else if (opcode is 0x100C2 or 0x10086 or 0x1006A or 0x1007F or 0x10082 or 0x1009F or 0x100A0 or 0x100A1 or 0x100A8)
        {
            at = 12;
            if (entry.Wire == 0) return packet;
            if (BitConverter.ToUInt16(packet, at) != entry.Source || entry.Removed) return [];
            if (opcode == 0x100C2) entry.Removed = true;
        }
        else return packet;
        BitConverter.GetBytes(entry.Wire).CopyTo(packet, at);
        return packet;
    }
}
