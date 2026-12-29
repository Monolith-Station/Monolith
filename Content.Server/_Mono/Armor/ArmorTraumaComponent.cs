using Content.Shared.FixedPoint;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._Mono.Armor;

[RegisterComponent]
public sealed partial class ArmorTraumaComponent : Component
{
    [DataField] public float GelReduction;
    [DataField] public FixedPoint2 GelCap;
    [DataField] public int StasisCharges;
    [DataField] public TimeSpan StasisDuration;
    [DataField] public TimeSpan Lull;
    [DataField] public float ReductionPerSecond;
    [DataField] public float LiningCapacity;
    [DataField] public float LiningSpent;
    [DataField] public string? ServiceQuality;
    [DataField] public float ServiceDelay;
    [DataField] public float ServiceCost;
    public float LiningReserve => LiningCapacity - LiningSpent;
}

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ArmorTraumaWearerComponent : Component
{
    public EntityUid Suit;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan HoldUntil;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan LiningReady;
}

[RegisterComponent]
public sealed partial class FieldTreatmentComponent : Component
{
    [DataField(required: true)] public FixedPoint2 DamageThreshold;
}
