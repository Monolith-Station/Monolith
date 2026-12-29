using System.Numerics;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Shipyard;

[Serializable, NetSerializable]
public sealed class ShipyardDockPickerRequest(uint requestId) : BoundUserInterfaceMessage
{
    public uint RequestId { get; } = requestId;
}

[Serializable, NetSerializable]
public sealed class ShipyardDockPickerSnapshot(uint requestId, List<ShipyardDockGrid> grids) : BoundUserInterfaceMessage
{
    public uint RequestId { get; } = requestId;
    public List<ShipyardDockGrid> Grids { get; } = grids;
}

[Serializable, NetSerializable]
public record struct ShipyardDockGrid(NetEntity Grid, string Name, ShipyardDockOutline Outline, List<Vector2> EdgeVertices, List<ShipyardDockPort> Ports);

[Serializable, NetSerializable]
public record struct ShipyardDockPort(NetEntity Dock, string Name, Vector2 Position);

[Serializable, NetSerializable]
public record struct ShipyardDockOutline(int TileSize, List<ShipyardDockTileRun> Runs);

[Serializable, NetSerializable]
public record struct ShipyardDockTileRun(Vector2i Start, int Length, int TileId);
