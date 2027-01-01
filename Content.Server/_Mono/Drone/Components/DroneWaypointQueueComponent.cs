using Content.Shared._Crescent.DroneControl;
using Robust.Shared.Map;

namespace Content.Server._Mono.Drone.Components;

[RegisterComponent, UnsavedComponent]
public sealed partial class DroneWaypointQueueComponent : Component
{
    public Queue<(DroneOrderType Type, EntityCoordinates Coordinates, EntityUid Console)> Waypoints = new();
    public float Elapsed;
    public float TimeOnTarget;
}

[ByRefEvent]
public record struct DroneRouteChangedEvent;
