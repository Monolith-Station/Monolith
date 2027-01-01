using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage.Prototypes;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Damage;

[Prototype]
public sealed partial class DamageFeedbackPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;

    [DataField(required: true)] public ProtoId<ReagentPrototype> DefaultBlood;
    [DataField(required: true)] public HashSet<ProtoId<DamageContainerPrototype>> SyntheticContainers = new();
    [DataField(required: true)] public Color SensorTint;
    [DataField(required: true)] public float SensorFailureDuration;
    [DataField(required: true)] public float ImpactDuration;
    [DataField(required: true)] public float FullImpactDamage;
    [DataField(required: true)] public float DeathDuration;
    [DataField(required: true)] public float RevivalDuration;
    [DataField(required: true)] public float SilenceDuration;
    [DataField(required: true)] public float HearingFade;
    [DataField(required: true)] public float DeathGain;
    [DataField(required: true)] public float CriticalGain;
    [DataField] public SoundSpecifier? Breathing;
}
