using AC2RE.Definitions;

namespace MODAC2.Server;

internal static class PacketFraming
{
    internal static void Validate(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 20 or > 2048 || BitConverter.ToUInt16(bytes[16..]) != bytes.Length - 20)
            throw new InvalidDataException("Datagram length does not match its header.");
        var flags = (NetPacket.Flag)BitConverter.ToUInt32(bytes[4..]);
        if ((flags & (NetPacket.Flag.SERVER_SWITCH | NetPacket.Flag.LOGON_ROUTE | NetPacket.Flag.REFERRAL)) != 0)
            throw new InvalidDataException("Client sent a server routing header.");
        var offset = 20;
        foreach (var flag in new[] { NetPacket.Flag.NAK, NetPacket.Flag.EMPTY_ACK })
        {
            if (!flags.HasFlag(flag)) continue;
            if (offset + 4 > bytes.Length) throw new InvalidDataException("Truncated packet acknowledgement list.");
            var count = BitConverter.ToUInt32(bytes[offset..]);
            if (count > 64 || (ulong)offset + 4 + count * 4 > (ulong)bytes.Length)
                throw new InvalidDataException("Invalid packet acknowledgement list length.");
            offset += 4 + (int)count * 4;
        }
    }
}
