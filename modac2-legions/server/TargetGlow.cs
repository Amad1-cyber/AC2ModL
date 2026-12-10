using System.Numerics;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>Native, persistent white light attached to the selected creature for its observer.</summary>
internal static class TargetGlow
{
    internal const uint Effect = 0x810002B2;
    internal const uint LightTable = 0x1E000048;

    internal static byte[] Load(DatReader portal)
    {
        MasterProperty.loadMasterProperties(portal);
        using var reader = portal.getFileReader(new DataId(LightTable));
        var table = new DBFXTable(reader);
        var effect = table.table[Effect].Single(data => data.defaultNode.hasLight);
        effect.defaultNode.packFlags |= FXNode.PackFlag.BONE_OFFSET;
        effect.defaultNode.boneOffset = new Vector3(0, 0.5f, 0);
        using var buffer = new MemoryStream();
        using var writer = new AC2Writer(buffer);
        effect.write(writer);
        return buffer.ToArray();
    }

    internal static void WriteVisual(BinaryWriter writer, uint visual, byte[] effect)
    {
        writer.Write(0x102u); writer.Write(visual);
        writer.Write(0x101u); writer.Write(0x40000002u);
        writer.Write(0x02000001u); writer.Write(Effect); writer.Write(1u);
        writer.Write(effect);
    }

    internal static RawMessage Message(WorldActor actor, ushort stamp, bool enabled) =>
        new(enabled ? 0x100A0u : 0x100A1u, OrderingType.VISUAL_ORDERED, Script2002.Build(writer =>
        {
            writer.Write(actor.Id); writer.Write(actor.Instance); writer.Write(stamp); writer.Write(Effect);
            if (enabled) writer.Write(1f);
        }));
}
