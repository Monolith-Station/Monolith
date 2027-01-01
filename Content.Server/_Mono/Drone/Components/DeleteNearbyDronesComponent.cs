namespace Content.Server._Mono.Drone.Components;

[RegisterComponent]
public sealed partial class DeleteNearbyDronesComponent : Component
{
    /// <summary>
    /// The distance at which nearby drones will be deleted;
    /// </summary>
    [DataField]
    public float Distance = 1500f;

    /// <summary>
    /// The maximum distance of the owning grid from 0, 0 that this component will function at.
    /// </summary>
    [DataField]
    public int MaximumFunctionalDistance = 30000;
}