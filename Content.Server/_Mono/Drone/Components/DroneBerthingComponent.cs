using System.Numerics;

namespace Content.Server._Mono.Drone.Components;

[RegisterComponent, UnsavedComponent]
public sealed partial class DroneBerthingComponent : Component
{
    public EntityUid Drone;
    public EntityUid Carrier;
    public EntityUid DronePort;
    public EntityUid CarrierPort;
    public EntityUid Console;
    public Vector2 Berth;
    public Angle Rotation;
    public Vector2 Staging;
    public List<Vector2> Route = [];
    public int NextWaypoint;
    public float TimeLeft;
    public bool FinalApproach;
    public bool Docked;
}
