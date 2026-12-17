namespace Content.Shared._Mono.Weapons.Ranged.Components;

/// Used for audio entities - don't put this on the gun!
[RegisterComponent]
public sealed partial class GunHullAudioStreamComponent : Component
{
    [DataField]
    public EntityUid Source;

    [DataField]
    public float BaseVolume;

    [DataField]
    public float VolumePerMeter;

    [DataField]
    public float MinVolume;

    [DataField]
    public float BasePitch;

    [DataField]
    public float PitchPerMeter;

    [DataField]
    public float MinPitch;
}
