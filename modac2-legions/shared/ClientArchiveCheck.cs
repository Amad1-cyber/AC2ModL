namespace MODAC2.WorldCraft;

public static class ClientArchiveCheck
{
    public static void Verify(string game, Action<int, string>? progress = null)
    {
        var files = new[] { "portal.dat", "cell_1.dat", "local_English.dat" };
        progress?.Invoke(1, "Opening native client archives");
        for (var i = 0; i < files.Length; i++)
        {
            using var stream = new FileStream(Path.Combine(game, files[i]), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new BinaryReader(stream); stream.Position = 300;
            if (r.ReadUInt32() != 0x5442) throw new InvalidDataException($"{files[i]} has an invalid DAT header.");
            var block = r.ReadUInt32(); var length = r.ReadUInt32(); stream.Position = 332; var root = r.ReadUInt32();
            if (length != stream.Length || block is < 256 or > 65536) throw new InvalidDataException($"{files[i]} is incomplete.");
            var pending = new Queue<uint>(); var seen = new HashSet<uint>(); pending.Enqueue(root);
            while (pending.TryDequeue(out var node))
            {
                if (!seen.Add(node)) throw new InvalidDataException($"{files[i]} has a cyclic native B-tree.");
                // Retail leaves terminate their child list with zero or the high-bit sentinel. The remaining
                // child slots (and the unused tail of a node) can contain old bytes, not live offsets.
                var data = new byte[0x4CC]; var at = node; var done = 0; var needed = 252;
                var chain = new HashSet<uint>();
                while (done < needed)
                {
                    if (at == 0) throw new InvalidDataException($"{files[i]} has an incomplete native node.");
                    if (!chain.Add(at)) throw new InvalidDataException($"{files[i]} has a cyclic native block chain.");
                    if ((ulong)at + block > (ulong)length) throw new InvalidDataException($"{files[i]} has a B-tree node outside the file. Repair this Remastery client.");
                    stream.Position = at; var next = r.ReadUInt32();
                    if ((next & 0x80000000) != 0) throw new InvalidDataException($"{files[i]} has a free block in its B-tree.");
                    var count = Math.Min(data.Length - done, (int)block - 4); stream.ReadExactly(data.AsSpan(done, count)); done += count; at = next;
                    if (done >= 252)
                    {
                        var used = BitConverter.ToUInt32(data, 248);
                        if (used > 61) throw new InvalidDataException($"{files[i]} has an invalid native node.");
                        needed = 252 + (int)used * 16;
                    }
                }
                var entries = BitConverter.ToUInt32(data, 248);
                if (entries > 61) throw new InvalidDataException($"{files[i]} has an invalid native node.");
                for (var child = 0; child <= entries; child++)
                {
                    var offset = BitConverter.ToUInt32(data, child * 4);
                    if (offset == 0 || (offset & 0x80000000) != 0) break;
                    pending.Enqueue(offset);
                }
            }
            progress?.Invoke((i + 1) * 100 / files.Length, $"{files[i]}: {seen.Count} full native nodes verified");
        }
    }
}
