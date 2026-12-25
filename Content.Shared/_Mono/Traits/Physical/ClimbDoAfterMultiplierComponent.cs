using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Traits;

/// <summary>
/// Component checked for in Shared\Climbing\ClimbSystem.
/// Multiplies climb doafter time of climbs initiated by an entity upon itself.
/// Doesn't improve forcing other entities onto surfaces.
/// </summary>

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ClimbDoAfterMultiplierComponent : Component
{
    [DataField, AutoNetworkedField]
    public float ClimbMultiplier = 1f;
}
