using System.Numerics;

namespace Content.Server._Mono.Drone.Components;

[RegisterComponent]
public sealed partial class DroneDockRouteComponent : Component
{
    /// <summary>
    /// Approach waypoints in the airlock's local coordinates, before the staging point.
    /// </summary>
    [DataField]
    public List<Vector2> Waypoints = new();
}
