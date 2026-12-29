using Content.Shared._Crescent.DroneControl;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Drone;

[Serializable, NetSerializable]
public sealed class DroneWaypointMessage(HashSet<NetEntity> selectedDrones, DroneOrderType order, NetCoordinates target, bool append) : BoundUserInterfaceMessage
{
    public HashSet<NetEntity> SelectedDrones = selectedDrones;
    public DroneOrderType Order = order;
    public NetCoordinates Target = target;
    public bool Append = append;
}

[Serializable, NetSerializable]
public sealed class DroneClearWaypointsMessage(HashSet<NetEntity> selectedDrones) : BoundUserInterfaceMessage
{
    public HashSet<NetEntity> SelectedDrones = selectedDrones;
}

[Serializable, NetSerializable]
public readonly record struct DroneWaypoint(DroneOrderType Order, NetCoordinates Coordinates, NetCoordinates? LastKnown = null);

[Serializable, NetSerializable]
public sealed class DroneWaypointStateMessage(NetEntity drone, List<DroneWaypoint> waypoints) : BoundUserInterfaceMessage
{
    public NetEntity Drone = drone;
    public List<DroneWaypoint> Waypoints = waypoints;
}
