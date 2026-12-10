using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>Bounds byte-array allocations in the reference packet parser by the actual datagram.</summary>
internal sealed class PacketReader(Stream input) : AC2Reader(input)
{
    public override byte[] ReadBytes(int count)
    {
        if (count < 0 || count > BaseStream.Length - BaseStream.Position)
            throw new InvalidDataException("Packet byte-array length exceeds the available data.");
        return base.ReadBytes(count);
    }
}
