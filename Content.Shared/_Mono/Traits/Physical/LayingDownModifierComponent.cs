using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Traits;

/// <summary>
/// Component used primarily by MobilityTrainingTraitSystem. Modifies values in LayingDownComponent.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class LayingDownModifierComponent : Component
{
    [DataField, AutoNetworkedField]
    public float StandUpMultiplier = 1f;
    [DataField, AutoNetworkedField]
    public float SpeedModMultiplier = 1f;

    /// <summary>
    /// Used by _Mono SharedLayingDown to override minimum speed if it falls below specified threshold due to hand occupation.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float HandsPenaltyMinSpeed = 0f;
}
