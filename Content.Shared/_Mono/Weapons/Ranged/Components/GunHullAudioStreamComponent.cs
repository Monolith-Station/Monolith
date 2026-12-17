using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Weapons.Ranged.Components;

/// Used for audio entities - don't put this on the gun!
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class GunHullAudioStreamComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Source;

    [DataField, AutoNetworkedField]
    public float BaseOcclusion;

    [DataField, AutoNetworkedField]
    public float OcclusionPerMeter;

    [DataField, AutoNetworkedField]
    public float MaxOcclusion;

    [DataField, AutoNetworkedField]
    public float BaseVolume;

    [DataField, AutoNetworkedField]
    public float VolumePerMeter;

    [DataField, AutoNetworkedField]
    public float MinVolume;

    [DataField, AutoNetworkedField]
    public float BasePitch;

    [DataField, AutoNetworkedField]
    public float PitchPerMeter;

    [DataField, AutoNetworkedField]
    public float MinPitch;
}
