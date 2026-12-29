namespace Content.Server._Mono.Drone.Components;

[RegisterComponent]
public sealed partial class DronePointServerComponent : Component
{
    [DataField(required: true)]
    public int Capacity;

    [DataField]
    public int TilesPerPoint = 30;
}
