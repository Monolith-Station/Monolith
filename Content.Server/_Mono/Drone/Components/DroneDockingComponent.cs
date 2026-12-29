namespace Content.Server._Mono.Drone.Components;

[RegisterComponent]
public sealed partial class DroneDockingComponent : Component
{
    [DataField]
    public float StagingDistance = 20f;

    [DataField]
    public float ApproachSpeed = 2f;

    [DataField]
    public float TransitSpeed = 8f;

    [DataField]
    public float Timeout = 120f;
}
