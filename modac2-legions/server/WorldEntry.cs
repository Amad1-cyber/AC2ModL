// SPDX-License-Identifier: AGPL-3.0-only
// World-entry message layouts follow Pyrealium (https://github.com/CrimsonMage/Pyrealium),
// crates/pyrealium/src/{world,bootstrap,movement}.rs, AGPL-3.0-only. See PYREALIUM-LICENSE.txt.
// Differences for the 2002 data: the player record 0x8100110F has one number field fewer.
using System.Text;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>The records world entry needs, read once from the game's portal.dat.</summary>
internal sealed class WorldData
{
    public WorldPopulation Population { get; private set; } = null!;
    /// <summary>The folder the world's DATs were read from (World Craft's land map reads the landscape from it again).</summary>
    public string GameDirectory { get; private set; } = "";
    private const uint PlayerEntity = 0x4700110F;
    private const uint PlayerPackage = 0x1AA4; // CPlayer in the client's script library

    private readonly byte[] _record;
    private readonly int _intCount;
    private readonly int _boolCountAt;
    private readonly int _tailAt;

    private WorldData(byte[] record)
    {
        _record = record;

        // Layout: header, self id, description, [int table], [bool table], 20 bytes, entity id.
        var recognised = record.Length > 60 && Word(0) == 0x2F && Word(4) == 0x8100110F && Word(8) == 0x00FFA002;
        if (recognised)
        {
            _intCount = (int)Word(52);
            _boolCountAt = 56 + 8 * _intCount;
            recognised = _intCount is >= 0 and <= 32 && _boolCountAt + 4 <= record.Length && Word(_boolCountAt) <= 64;
        }
        if (recognised)
        {
            _tailAt = _boolCountAt + 4 + 8 * (int)Word(_boolCountAt);
            recognised = _tailAt + 24 == record.Length;
        }
        if (!recognised)
            throw new InvalidDataException("The player record 0x8100110F has an unknown layout.");
    }

    private uint Word(int offset) => BitConverter.ToUInt32(_record, offset);

    public static WorldData Load(string gameDirectory)
    {
        using var portal = new DatReader(Path.Combine(gameDirectory, "portal.dat"));
        var id = new DataId(0x8100110F);
        if (!portal.contains(id))
            throw new InvalidDataException("portal.dat has no player record 0x8100110F.");
        var world = new WorldData(portal.readFileBytes(id));
        world.Population = WorldPopulation.Load(gameDirectory);
        world.GameDirectory = gameDirectory;
        return world;
    }

    // ---------- messages (bodies, without the opcode) ----------

    public static byte[] CreatePlayer(ulong id) => Build(data =>
    {
        data.Write(id);
        data.Write(1u); // region
    });

    /// <summary>
    /// The character's object: its body, then its physics (instance, the visual ordering stamp the next visual update follows,
    /// its combat mode, where it stands), then its description. A player entering starts at stamp 0 in peace; another player
    /// who starts seeing them is given their stamp and mode as they are now (the connection's BehaviorStamp and CombatMode).
    /// </summary>
    public byte[] CreateObject(SavedCharacter character, Placement at, ushort instance, ushort visualStamp = 0, uint mode = 0x40000001u, bool crown = true) => Build(data =>
    {
        data.Write(character.Id);
        data.Write(Appearance.VisualDesc(character, crown));

        data.Write(0x8080u); // physics: position and mode present
        data.Write(instance);
        data.Write(visualStamp); // visual ordering stamp
        data.Write(mode);
        data.Write(at.Cell);
        data.Write(at.X);
        data.Write(at.Y);
        data.Write(at.Z);
        var half = at.Heading * MathF.PI / 255f;
        data.Write(MathF.Cos(half)); // orientation w, x, y, z
        data.Write(0f);
        data.Write(0f);
        data.Write(-MathF.Sin(half));
        data.Write(0UL); // four position timestamps

        WriteDescription(data, character.Name);
    });

    public byte[] PlayerDescription(SavedCharacter character) => Build(data =>
    {
        data.Write(Word(0) | 0x800); // adds the long-number table
        data.Write(Word(4));
        WriteDescription(data, character.Name);

        var numbers = Table(56, _intCount);
        foreach (var (key, value) in new (uint, uint)[]
        {
            (0x100, character.RawHealth), (0x101, character.RawVigor),
            (0x102, character.Health), (0x103, character.Vigor),
            (0x107, character.HealthCap), (0x108, character.VigorCap),
            (0x12E, character.Level), (0xC1C, character.Gold),
            // ContainerMaxCapacity (IntStat 280): how many places the pack has. The reference server sets it on every player
            // (78 there); the Legions 7160 pack grid is sized from it, so without it the pack shows no places.
            // (experiment: the reference's pack capacity is the sum of its segments, 42 + 3 x 12 = 78)
            (0x118, Experiment.Has("cap78") ? 78u : Experiment.Has("cap286") ? (uint)Backpack.Capacity + 36u : Experiment.Has("nocap") ? 0u : (uint)Backpack.Capacity),
            (0x122, (uint)character.Species), (0x123, (uint)character.Sex), (0x124, (uint)character.Class),
            // The 32-bit copies of total and available experience (see Script2002.SendExperience).
            (0x12C, (uint)Math.Min(character.Experience, uint.MaxValue)), (0x12D, (uint)Math.Min(character.AvailableExperience, uint.MaxValue)),
        })
            numbers[key] = value;
        WriteTable(data, numbers);

        var flags = Table(_boolCountAt + 4, (int)Word(_boolCountAt));
        flags[0x117] = 0; // not dead
        WriteTable(data, flags);

        data.Write(_record, _tailAt, 20);
        data.Write(Appearance.Find(character.Species, character.Sex)!.Entity);

        data.Write(2u); // experience, unspent experience
        data.Write(0x12Cu);
        data.Write(character.Experience);
        data.Write(0x12Du);
        data.Write(character.AvailableExperience);
    });

    private void WriteDescription(BinaryWriter data, string name)
    {
        data.Write(Word(8) | 0x02000004u | 1u); // adds script package, entity and name
        data.Write(PlayerPackage);
        data.Write(PlayerEntity);
        data.Write(_record, 12, 4);
        WriteLiteralText(data, name);
        data.Write(_record, 16, 36);
    }

    /// <summary>A StringInfo holding literal text.</summary>
    private static void WriteLiteralText(BinaryWriter data, string text)
    {
        data.Write(new byte[10]); // no string table, id or variables
        data.Write((ushort)1); // literal present
        data.Write((ushort)text.Length);
        var bytes = Encoding.Unicode.GetBytes(text);
        AC2Crypto.encrypt(bytes, 0, bytes.Length);
        data.Write(bytes);
        while (data.BaseStream.Position % 4 != 0) data.Write((byte)0);
    }

    private Dictionary<uint, uint> Table(int offset, int count) =>
        Enumerable.Range(0, count).ToDictionary(i => Word(offset + 8 * i), i => Word(offset + 8 * i + 4));

    // These tables use 11 buckets (size index 0).
    private static void WriteTable(BinaryWriter data, Dictionary<uint, uint> table)
    {
        data.Write((uint)table.Count);
        foreach (var (key, value) in table.OrderBy(p => p.Key % 11).ThenBy(p => p.Key))
        {
            data.Write(key);
            data.Write(value);
        }
    }

    private static byte[] Build(Action<BinaryWriter> write)
    {
        var buffer = new MemoryStream();
        using var data = new BinaryWriter(buffer);
        write(data);
        data.Flush();
        return buffer.ToArray();
    }

    // ---------- client position ----------

    /// <summary>Body of the client's position update (opcode removed). Null if it is not usable.</summary>
    public static Placement? ReadPosition(ReadOnlySpan<byte> body)
    {
        if (body.Length < 40) return null;
        var cell = BitConverter.ToUInt32(body[8..]);
        var x = BitConverter.ToSingle(body[12..]);
        var y = BitConverter.ToSingle(body[16..]);
        var z = BitConverter.ToSingle(body[20..]);
        if (cell == 0 || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return null;
        return new Placement(cell, x, y, z, body[27]); // heading is the top byte of the motion word
    }
}

/// <summary>A message whose body is already serialized.</summary>
internal sealed class RawMessage(uint code, OrderingType ordering, byte[] body) : INetMessage
{
    public NetBlobId.Flag blobFlags => NetBlobId.Flag.NONE;
    public NetQueue queueId => NetQueue.EVENT;
    public MessageOpcode opcode => (MessageOpcode)code;
    public OrderingType orderingType => ordering;
    public void write(AC2Writer data) => data.Write(body);
    internal byte[] Body => body;
    internal RawMessage WithOrdering(OrderingType type) => new(code, type, body) { Text = Text };
    /// <summary>A chat line's words (<see cref="Script2002.Chat"/>), for a development world's chat log (<c>--log-chat</c>).</summary>
    public string? Text { get; set; }
}

/// <summary>Message numbers used in the world.</summary>
internal static class Op
{
    public const uint CreateObject = 0x10058;
    public const uint CreatePlayer = 0x10060;
    public const uint PlayerDescription = 0x10068;
    public const uint ClientPosition = 0x1008E;
    public const uint ClientForceCreate = 0x1008F;
    public const uint ClientLookAt = 0x100C8;
    public const uint SceneRenderingComplete = 0x100D1;
}
