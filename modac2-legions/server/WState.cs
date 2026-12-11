using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>
/// One member of a 2002 game-data record (the 0x70xxxxxx "WState" records that hold skills, advancement tables,
/// recipes and the like). A member is either a reference to another record (<see cref="Extra"/>), or a list of
/// words (<see cref="Fields"/>), a text (<see cref="Text"/>) or a hash (<see cref="Hash"/>).
/// </summary>
internal sealed record WStateMember(uint Id, uint Flags, uint Extra, uint[] Fields, StringInfo? Text, Dictionary<uint, uint>? Hash)
{
    public bool IsReference => (Flags & 0x20000000) != 0;

    /// <summary>
    /// The raw words of a native member other than a text or a hash, as the native reader consumed them (at most 256). A skill's
    /// effect lists are natives of type 0x65 (RList) whose words are <c>[count][member ids]</c>.
    /// </summary>
    public uint[]? Native { get; init; }
    /// <summary>The installed script class of this node, needed to distinguish recipe actions with similar word counts.</summary>
    public ushort Package { get; init; }
}

internal static class WState
{
    private const int MaxMembers = 2048, MaxHashEntries = 4096, MaxWords = 512, MaxNativeWords = 256;

    /// <summary>
    /// Reads every member of a record, or null when it is not laid out as expected.
    /// The first member holds the record's own words; the others are looked up by id.
    /// <paramref name="nativeWords"/> is how many words of a native member are kept: a Legions craft table of 150 levels (64-bit
    /// numbers) needs about 300, more than the 256 every other reader keeps.
    /// </summary>
    public static List<WStateMember>? Read(byte[] bytes, int nativeWords = MaxNativeWords)
    {
        try
        {
            using var data = new AC2Reader(new MemoryStream(bytes));
            data.ReadUInt64();
            var count = data.ReadUInt32();
            if (count is 0 or > MaxMembers) return null;
            var ids = Enumerable.Range(0, (int)count).Select(_ => data.ReadUInt32()).ToArray();
            var members = new List<WStateMember>((int)count);
            foreach (var id in ids)
            {
                var flags = data.ReadUInt32();
                if ((flags & 0x20000000) != 0)
                {
                    members.Add(new WStateMember(id, flags, data.ReadUInt32(), [], null, null));
                    continue;
                }
                data.ReadUInt32();
                var native = data.ReadUInt16(); var package = data.ReadUInt16();
                StringInfo? text = null;
                Dictionary<uint, uint>? hash = null;
                uint[]? raw = null;
                if (native == 0x6A) text = new StringInfo(data);
                else if (native is 1 or 0x11)
                {
                    var entries = data.ReadUInt32() & 0xFFFFFF;
                    if (entries > MaxHashEntries) return null;
                    hash = new Dictionary<uint, uint>((int)entries);
                    for (var i = 0; i < entries; i++) hash[data.ReadUInt32()] = data.ReadUInt32();
                }
                else if (native != 0)
                {
                    var start = data.BaseStream.Position;
                    HeapObjectManager.read(data, (NativeType)native);
                    var end = data.BaseStream.Position;
                    data.BaseStream.Position = start;
                    raw = Enumerable.Range(0, (int)Math.Min(nativeWords, (end - start) / 4)).Select(_ => data.ReadUInt32()).ToArray();
                    data.BaseStream.Position = end;
                }
                var length = data.ReadUInt32();
                if (length > MaxWords) return null;
                var fields = Enumerable.Range(0, (int)length).Select(_ => data.ReadUInt32()).ToArray();
                data.ReadBytes((int)length); data.Align(4);
                members.Add(new WStateMember(id, flags, 0, fields, text, hash) { Native = raw, Package = package });
            }
            return members;
        }
        catch (Exception) { return null; }
    }

    public static WStateMember? Find(List<WStateMember> members, uint id) => members.FirstOrDefault(m => m.Id == id);

    /// <summary>The hash a root word points at, or an empty one when the word is a "none" marker.</summary>
    public static Dictionary<uint, uint> HashAt(List<WStateMember> members, uint id) =>
        Find(members, id)?.Hash ?? new Dictionary<uint, uint>();
}
