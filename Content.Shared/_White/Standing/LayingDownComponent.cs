// Mono Start
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
// Mono End
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom; // Mono

namespace Content.Shared._White.Standing;

// Mono
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class LayingDownComponent : Component
{
    [DataField, AutoNetworkedField, ViewVariables(VVAccess.ReadWrite)]
    public float StandingUpTime { get; set; } = 1.5f;

    [DataField, AutoNetworkedField, ViewVariables(VVAccess.ReadWrite)]
    public float SpeedModify { get; set; } = .3f;

    /// <summary>
    /// Modifier to ground friction and acceleration while crawling.
    /// </summary>
    [DataField]
    public float FrictionModifier = 0.4f;

    [DataField]
    public float WeightlessModifier = 0.1f;

    /// <summary>
    /// Minimum delay after lying down or taking interrupting damage before starting to stand.
    /// </summary>
    [DataField]
    public TimeSpan KnockdownDuration = TimeSpan.FromSeconds(0.5);

    [DataField]
    public FixedPoint2 DamageThreshold = 5;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan StandBlockedUntil;

    [DataField]
    public float ForceStandStamina = 10f;

    [DataField]
    public SoundSpecifier ForceStandSound = new SoundPathSpecifier("/Audio/Effects/thudswoosh.ogg");
}
