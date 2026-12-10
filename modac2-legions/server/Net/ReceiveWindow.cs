namespace MODAC2.Server;

/// <summary>Acknowledges only contiguous packets, retaining gaps until retransmitted.</summary>
internal sealed class ReceiveWindow
{
    internal const uint Capacity = 4096;
    private readonly HashSet<uint> _ahead = new();
    public uint Contiguous { get; private set; } = 1;
    private uint _highest = 1;

    public bool Receive(uint sequence)
    {
        if (sequence <= Contiguous || (ulong)sequence > (ulong)Contiguous + Capacity) return false;
        if (!_ahead.Add(sequence)) return false;
        _highest = Math.Max(_highest, sequence);
        while (Contiguous < uint.MaxValue && _ahead.Remove(Contiguous + 1)) Contiguous++;
        return true;
    }

    public List<uint> Missing(int maximum = 32)
    {
        var result = new List<uint>();
        for (var n = (ulong)Contiguous + 1; n < _highest && result.Count < maximum; n++)
            if (!_ahead.Contains((uint)n)) result.Add((uint)n);
        return result;
    }
}
