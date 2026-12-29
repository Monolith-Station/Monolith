using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent]
public sealed partial class CrocusDistantShotComponent : Component;

[Prototype]
public sealed partial class CrocusAmbiencePrototype : IPrototype
{
    public static ProtoId<CrocusAmbiencePrototype> Settings = "Crocus";

    [IdDataField] public string ID { get; private set; } = default!;

    [DataField(required: true)] public float Gain;
    [DataField(required: true)] public SoundSpecifier Forest = default!;
    [DataField(required: true)] public SoundSpecifier NightForest = default!;
    [DataField(required: true)] public float NightLightThreshold;
    [DataField(required: true)] public SoundSpecifier Winter = default!;
    [DataField(required: true)] public SoundSpecifier Wind = default!;
    [DataField(required: true)] public SoundSpecifier Tunnel = default!;
    [DataField(required: true)] public int WindLevel;
    [DataField(required: true)] public int FadeDistance;
    [DataField(required: true)] public float ExposureFadeTime;
    [DataField(required: true)] public float CrossfadeTime;
    [DataField(required: true)] public TimeSpan RecheckInterval;
    [DataField(required: true)] public SoundSpecifier CloseThunder = default!;
    [DataField(required: true)] public SoundSpecifier FarThunder = default!;
    [DataField(required: true)] public float CloseThunderRange;
    [DataField(required: true)] public float ThunderSpeed;
    [DataField(required: true)] public float CloseGunfireRange;
    [DataField(required: true)] public AudioParams DistantShot;
    [DataField(required: true)] public float DistantShotDuration;
    [DataField(required: true)] public float DistantShotOcclusion;
    [DataField(required: true)] public float DistantShotOcclusionPerMeter;
    [DataField(required: true)] public SoundSpecifier DistantHeavyShot = default!;
    [DataField(required: true)] public SoundSpecifier DistantLaunch = default!;
    [DataField] public HashSet<EntProtoId> Launchers = new();
}
