using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Body;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class AdaptivePlatingComponent : Component
{
    public override bool SendOnlyToOwner => true;
    [DataField(required: true)] public SoundSpecifier EngageSound = default!;
    [DataField(required: true), AutoNetworkedField] public float Step;
    [DataField(required: true), AutoNetworkedField] public int Limit;
    [DataField(required: true), AutoNetworkedField] public TimeSpan Memory;
    [AutoNetworkedField] public ProtoId<DamageTypePrototype>? Type;
    [AutoNetworkedField] public int Hits;
    [AutoNetworkedField] public FixedPoint2 Blocked;
    [DataField(required: true)] public SoundSpecifier DeflectSound = default!;
    [DataField(required: true)] public TimeSpan SoundInterval;
    public TimeSpan NextSound;
    [AutoNetworkedField] public TimeSpan Expires;
    [AutoNetworkedField] public TimeSpan DisabledUntil;
}

[RegisterComponent]
public sealed partial class TraumaLockComponent : Component
{
    [DataField(required: true)] public EntProtoId Action;
    [DataField(required: true)] public TimeSpan Duration;
    [DataField(required: true)] public SoundSpecifier EngageSound = default!;
    [DataField(required: true)] public SoundSpecifier ReleaseSound = default!;
    [DataField(required: true)] public float Resistance;
    [DataField(required: true)] public float SpeedModifier;
    [DataField(required: true)] public float StaminaCost;
    [DataField(required: true)] public TimeSpan Cooldown;
    public EntityUid? ActionId;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class TraumaLockedComponent : Component
{
    [AutoNetworkedField] public TimeSpan Until;
    [AutoNetworkedField] public float SpeedModifier;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class KineticHeartComponent : Component
{
    public override bool SendOnlyToOwner => true;
    [DataField(required: true)] public EntProtoId Action;
    [DataField(required: true)] public SoundSpecifier ReadySound = default!;
    [DataField(required: true)] public SoundSpecifier PulseSound = default!;
    [DataField(required: true)] public EntProtoId ImpactEffect;
    [DataField(required: true), AutoNetworkedField] public float Capacity;
    [DataField(required: true), AutoNetworkedField] public float Minimum;
    [DataField(required: true), AutoNetworkedField] public float Decay;
    [DataField(required: true), AutoNetworkedField] public TimeSpan DecayDelay;
    [DataField(required: true)] public float Range;
    [DataField(required: true)] public float ThrowDistance;
    [DataField(required: true)] public float ItemMultiplier;
    [DataField(required: true)] public float ConeCosine;
    [DataField(required: true), AutoNetworkedField] public float KnockdownThreshold;
    [DataField(required: true)] public TimeSpan Knockdown;
    [AutoNetworkedField] public float Charge;
    [AutoNetworkedField] public TimeSpan LastHit;
    public EntityUid? ActionId;

    public float ChargeAt(TimeSpan now)
    {
        var elapsed = Math.Max(0f, (float) (now - LastHit - DecayDelay).TotalSeconds);
        return Math.Max(0f, Charge - elapsed * Decay);
    }
}

[RegisterComponent]
public sealed partial class TraumaReservoirComponent : Component
{
    [DataField(required: true)] public EntProtoId Action;
    [DataField(required: true)] public FixedPoint2 Capacity;
    [DataField(required: true)] public float Fraction;
    [DataField(required: true)] public TimeSpan Duration;
    [DataField(required: true)] public int RepaymentSeconds;
    [DataField(required: true)] public SoundSpecifier EngageSound = default!;
    [DataField(required: true)] public SoundSpecifier ReleaseSound = default!;
    public EntityUid? ActionId;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DeferredTraumaComponent : Component
{
    public override bool SendOnlyToOwner => true;
    public DamageSpecifier Debt = new();
    [AutoNetworkedField] public FixedPoint2 Stored;
    [AutoNetworkedField] public TimeSpan LastIntake;
    [AutoNetworkedField] public FixedPoint2 Capacity;
    [AutoNetworkedField] public TimeSpan Release;
    [AutoNetworkedField] public TimeSpan End;
    public TimeSpan NextTick;
    public int Remaining;
}

public sealed partial class KineticPulseEvent : WorldTargetActionEvent;

[RegisterComponent, NetworkedComponent]
public sealed partial class TraumaBypassActiveComponent : Component;
public sealed partial class LockTraumaEvent : InstantActionEvent;
public sealed partial class DeferTraumaEvent : InstantActionEvent;
public sealed partial class CirculatoryLinkEvent : EntityTargetActionEvent;
public sealed partial class CycleCirculatoryModeEvent : InstantActionEvent;
