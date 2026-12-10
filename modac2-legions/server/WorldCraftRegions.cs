using System.Numerics;
using MODAC2.WorldCraft;

namespace MODAC2.Server;

internal sealed class WorldCraftRegion(CraftRegion region)
{
    private readonly uint _cell = region.Centre.CellId;
    private readonly Vector3 _centre = new(region.Centre.X, region.Centre.Y, region.Centre.Z);
    private readonly Vector3 _half = new(region.HalfWidth, region.HalfDepth, region.HalfHeight);
    public string Name => region.Name;
    public string Message => region.Message;
    public CraftRegionKind Kind => region.Kind;

    private Vector3? Relative(Placement position)
    {
        var point = new Vector3(position.X, position.Y, position.Z) - _centre;
        if (position.Cell == _cell) return point;
        if (!OutdoorGrid.IsOutdoor(_cell) || !OutdoorGrid.IsOutdoor(position.Cell)) return null;
        point.X += ((int)(position.Cell >> 24) - (int)(_cell >> 24)) * OutdoorGrid.Block;
        point.Y += ((int)((position.Cell >> 16) & 255) - (int)((_cell >> 16) & 255)) * OutdoorGrid.Block;
        return point;
    }

    public bool Contains(Placement position) => Relative(position) is { } p &&
        Math.Abs(p.X) <= _half.X && Math.Abs(p.Y) <= _half.Y && Math.Abs(p.Z) <= _half.Z;

    /// <summary>Tests the full segment so a position report cannot jump past a thin boundary.</summary>
    public bool Enters(Placement from, Placement to)
    {
        if (Contains(from)) return false;
        if (Contains(to)) return true;
        if (Relative(from) is not { } a || Relative(to) is not { } b) return false;
        var delta = b - a;
        var low = 0f;
        var high = 1f;
        return Clip(a.X, delta.X, _half.X, ref low, ref high) &&
            Clip(a.Y, delta.Y, _half.Y, ref low, ref high) &&
            Clip(a.Z, delta.Z, _half.Z, ref low, ref high);
    }

    private static bool Clip(float start, float delta, float half, ref float low, ref float high)
    {
        if (delta == 0) return Math.Abs(start) <= half;
        var near = (-half - start) / delta;
        var far = (half - start) / delta;
        low = Math.Max(low, Math.Min(near, far));
        high = Math.Min(high, Math.Max(near, far));
        return low <= high;
    }
}

internal sealed partial class GameServer
{
    private WorldCraftRegion[] _craftRegions = [];

    private WorldCraftRegion? CraftRegionAt(Placement at, CraftRegionKind kind) =>
        _craftRegions.FirstOrDefault(r => r.Kind == kind && r.Contains(at));

    private bool BlockCraftMove(Connection client, Placement from, Placement to)
    {
        foreach (var region in _craftRegions)
        {
            if (region.Kind != CraftRegionKind.Barrier || !region.Enters(from, to)) continue;
            PutBack(client, from, to.Cell);
            if (Elapsed >= client.NextRegionNotice)
            {
                client.Send(Script2002.Chat($"You cannot enter {region.Name}.", 8));
                client.NextRegionNotice = Elapsed + 2;
            }
            return true;
        }
        return false;
    }

    private void ApplyCraftMove(Connection client, SavedCharacter who, Placement from, Placement to)
    {
        foreach (var region in _craftRegions)
        {
            if (region.Kind is not (CraftRegionKind.Trigger or CraftRegionKind.Kill) || !region.Enters(from, to)) continue;
            if (region.Kind == CraftRegionKind.Kill) { KillPlayer(client, who, region.Name); return; }
            client.Send(Script2002.Chat(region.Message, 8));
        }
    }
}
