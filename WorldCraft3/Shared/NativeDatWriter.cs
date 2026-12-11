using AC2RE.Definitions;

namespace WorldCraft3;

/// <summary>Builds a compact DAT with new/expanded records and a fresh B-tree; the installed source is read-only.</summary>
internal sealed class NativeDatWriter : IDisposable
{
    private readonly FileStream _file;
    private readonly uint _blockSize;
    private readonly List<(uint Id, uint Offset, uint Size, uint Date)> _entries = new();
    private readonly byte[] _header;

    public NativeDatWriter(string path, DatReader source, bool append = false)
    {
        if (source.header.transactInfo.type != 0) throw new InvalidDataException("Source DAT has an unfinished transaction.");
        _blockSize = source.header.fileInfo.blockSize;
        if (_blockSize is < 256 or > 65536 || (_blockSize & (_blockSize - 1)) != 0)
            throw new InvalidDataException("Unsupported DAT block size.");
        // The cell archive uses 256-byte data blocks, while its disk header extends beyond the first block.
        source.data.BaseStream.Position = 0;
        var headerSize = (int)Math.Max(512u, _blockSize);
        _header = source.data.ReadBytes(headerSize);
        if (_header.Length != headerSize) throw new InvalidDataException("The source DAT header is incomplete.");
        _file = new FileStream(path, append ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        if (!append) _file.Write(_header);
    }

    private uint Blocks(byte[] bytes)
    {
        var start = checked((uint)_file.Length); var payload = (int)_blockSize - 4;
        var count = Math.Max(1, (bytes.Length + payload - 1) / payload);
        if ((ulong)start + (ulong)count * _blockSize >= 0x80000000UL)
            throw new InvalidDataException("Remastered DAT exceeds the 2002 archive offset limit.");
        var block = new byte[_blockSize];
        for (var i = 0; i < count; i++)
        {
            Array.Clear(block);
            BitConverter.GetBytes(i + 1 < count ? start + (uint)(i + 1) * _blockSize : 0u).CopyTo(block, 0);
            var length = Math.Min(payload, bytes.Length - i * payload);
            if (length > 0) bytes.AsSpan(i * payload, length).CopyTo(block.AsSpan(4));
            _file.Position = _file.Length; _file.Write(block);
        }
        return start;
    }

    public void Add(uint id, byte[] bytes, uint date) => _entries.Add((id, Blocks(bytes), checked((uint)bytes.Length), date));
    public void AddExisting(BTEntry entry) => _entries.Add((entry.did.id, entry.offset, checked((uint)entry.size), entry.date));

    public void Complete()
    {
        var ordered = _entries.OrderBy(e => e.Id).ToArray();
        if (ordered.Select(e => e.Id).Distinct().Count() != ordered.Length) throw new InvalidDataException("Duplicate DAT identity.");
        var position = 0;
        long Capacity(int height) => height == 1 ? 61 : 61 + 62 * Capacity(height - 1);
        var height = 1; while (Capacity(height) < ordered.Length) height++;
        uint Node(int count, int level)
        {
            var children = level == 1 ? 0 : Math.Max(2, (int)Math.Ceiling((count + 1d) / (Capacity(level - 1) + 1d)));
            // Native client 6330 reads a complete 0x4CC-byte BTNode even when NumEntries is small.
            // A count-sized node passes AC2RE's variable-sized reader but fails the game's fixed-sized stream.
            var data = new byte[0x4CC];
            var nodeEntries = new List<(uint Id, uint Offset, uint Size, uint Date)>();
            if (level == 1)
                for (var i = 0; i < count; i++) nodeEntries.Add(ordered[position++]);
            else
            {
                var remaining = count - children + 1;
                for (var i = 0; i < children; i++)
                {
                    var childCount = remaining / (children - i); remaining -= childCount;
                    BitConverter.GetBytes(Node(childCount, level - 1)).CopyTo(data, i * 4);
                    if (i + 1 < children) nodeEntries.Add(ordered[position++]);
                }
            }
            BitConverter.GetBytes((uint)nodeEntries.Count).CopyTo(data, 248);
            for (var i = 0; i < nodeEntries.Count; i++)
            {
                var e = nodeEntries[i]; var at = 252 + i * 16;
                BitConverter.GetBytes(e.Id).CopyTo(data, at); BitConverter.GetBytes(e.Offset).CopyTo(data, at + 4);
                BitConverter.GetBytes(e.Size).CopyTo(data, at + 8); BitConverter.GetBytes(e.Date).CopyTo(data, at + 12);
            }
            return Blocks(data);
        }
        var root = Node(ordered.Length, height);
        // Keep a native free chain and a 1 MiB allocation boundary, as the installed archives do.
        var firstFree = checked((uint)_file.Length);
        var length = (_file.Length + 1048576 + 1048575) / 1048576 * 1048576;
        if (length >= 0x80000000L) throw new InvalidDataException("Native DAT offset limit exceeded.");
        var finalFree = checked((uint)(length - _blockSize));
        var free = new byte[_blockSize];
        for (var at = firstFree; at <= finalFree; at += _blockSize)
        {
            BitConverter.GetBytes(0x80000000u | (at < finalFree ? at + _blockSize : 0)).CopyTo(free, 0);
            _file.Position = at; _file.Write(free);
        }
        BitConverter.GetBytes(checked((uint)_file.Length)).CopyTo(_header, 308);
        foreach (var at in new[] { 320, 324, 328, 336, 340, 344 }) BitConverter.GetBytes(0u).CopyTo(_header, at);
        BitConverter.GetBytes(firstFree).CopyTo(_header, 320);
        BitConverter.GetBytes(finalFree).CopyTo(_header, 324);
        BitConverter.GetBytes((finalFree - firstFree) / _blockSize + 1).CopyTo(_header, 328);
        BitConverter.GetBytes(root).CopyTo(_header, 332);
        _file.Position = 0; _file.Write(_header); _file.Flush(true);
    }
    public void Dispose() => _file.Dispose();
}
