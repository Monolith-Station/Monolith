using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Weapons.Ranged.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class GunHullAudioComponent : Component
{
    /// <summary>
    /// override for gun audio (optional)
    /// </summary>
    [DataField]
    public SoundSpecifier? Sound;

    [DataField]
    public float Volume = -12f;

    [DataField]
    public float VolumePerMeter;

    [DataField]
    public float MinVolume;

    [DataField]
    public float Occlusion = 1.05f;

    [DataField]
    public float MaxOcclusion = 1.35f;

    [DataField]
    public float OcclusionPerMeter = 0.025f;

    [DataField]
    public float PitchScale = 0.9f;

    [DataField]
    public float PitchPerMeter = -0.004f;

    [DataField]
    public float MinPitchScale = 0.78f;

    [DataField]
    public float MaxDistance = 48f;

    [DataField]
    public float RolloffFactor = 0.3f;

    /// <summary>
    /// audio preset name (use the room echo preset names) (null for just occlusion)
    /// </summary>
    [DataField]
    public string? EffectPreset;

    /// <summary>
    /// play for looping gunshot audio strats
    /// </summary>
    [DataField]
    public bool PlayOnLoopStart = true;

    /// <summary>
    /// play for individual shots when not looping, but also plays always when AlsoPlayWhileLooping is true
    /// </summary>
    [DataField]
    public bool PlayOnShot = true;

    /// <summary>
    /// play every shot even when loop active
    /// </summary>
    [DataField]
    public bool AlsoPlayWhileLooping = false;
}
