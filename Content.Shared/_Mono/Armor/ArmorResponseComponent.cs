using Content.Shared.FixedPoint;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mono.Armor;

[RegisterComponent]
public sealed partial class ArmorResponseComponent : Component
{
    [DataField] public float ImpactReduction;
    [DataField] public FixedPoint2 SteadyThreshold;
    [DataField] public float PainRelief;
    [DataField] public TimeSpan PainDuration;
    [DataField] public TimeSpan PainCooldown;
    [DataField] public float WindRelief;
    [DataField] public TimeSpan WindDuration;
    [DataField] public float TriggerFraction;
    [DataField] public float RearmFraction;
}

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ArmorResponseWearerComponent : Component
{
    public EntityUid? Suit;
    public FixedPoint2 RearmBelow;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan PainReady;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
public sealed partial class ArmorReliefComponent : Component
{
    [AutoNetworkedField] public float Relief;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan PainUntil;
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan WindUntil;
}
