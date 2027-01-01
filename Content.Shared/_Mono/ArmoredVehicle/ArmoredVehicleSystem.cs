using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Movement.Systems;
using Content.Shared.Weapons.Hitscan.Components;
using Robust.Shared.GameStates;
using Robust.Shared.Physics.Events;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ArmoredVehicle;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ArmoredHullComponent : Component
{
    [AutoNetworkedField] public bool EngineRunning;
    [DataField(required: true)] public float ReverseSpeed;
    [DataField(required: true)] public float CoastDeceleration;
    [DataField(required: true)] public float Braking;
    /// <summary>Minimum radius of the hull center's path in meters.</summary>
    [DataField(required: true)] public float TurnRadius;
    /// <summary>Maximum steering rate in degrees per second.</summary>
    [DataField(required: true)] public float TurnRate;
    [DataField(required: true)] public float MinimumRollSpeed;
    [DataField(required: true)] public float MinimumRamSpeed;
    /// <summary>Blunt damage to the target per squared m/s of closing speed.</summary>
    [DataField(required: true)] public float RamDamage;
    /// <summary>Additional structural damage as a multiple of the ram's blunt damage.</summary>
    [DataField(required: true)] public float StructuralRamMultiplier;
    /// <summary>Fraction of approach speed retained after breaching a structure.</summary>
    [DataField(required: true)] public float BreachSpeedFraction;
    [DataField(required: true)] public float PenetrationThreshold;
    [DataField(required: true)] public int MinimumPenetratingDamage;

    public bool CanPenetrate(float damage, float penetration)
    {
        return damage >= MinimumPenetratingDamage && penetration >= PenetrationThreshold;
    }
}

[Serializable, NetSerializable]
public enum ArmoredHullVisuals : byte
{
    Rolling,
}

[RegisterComponent, NetworkedComponent]
public sealed partial class VehicleRampComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ArmoredDriverSeatComponent : Component;

[Serializable, NetSerializable]
public sealed partial class EnterDriverHatchEvent : SimpleDoAfterEvent;

public sealed partial class ToggleVehicleCabinViewEvent : InstantActionEvent;

public sealed partial class ToggleVehicleDisplayEvent : InstantActionEvent;

public sealed partial class ArmoredVehicleSystem : EntitySystem
{
    [Dependency] private DamageableSystem _damage = default!;

    public bool CanPenetrate(ArmoredHullComponent hull, HitscanBasicDamageComponent? shot)
    {
        if (shot == null)
            return false;

        var damage = shot.Damage;
        if (_damage.UniversalHitscanDamageModifier != 1f)
            damage *= _damage.UniversalHitscanDamageModifier;

        return hull.CanPenetrate(damage.GetTotal().Float(), shot.ArmorPenetration);
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ArmoredHullComponent, PreventCollideEvent>(OnCollide);
        SubscribeLocalEvent<ArmoredHullComponent, RefreshMovementSpeedModifiersEvent>(OnSpeed);
    }

    private void OnSpeed(Entity<ArmoredHullComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (!ent.Comp.EngineRunning)
            args.ModifySpeed(0f);
    }

    private void OnCollide(Entity<ArmoredHullComponent> ent, ref PreventCollideEvent args)
    {
        if (HasComp<VehicleRampComponent>(args.OtherEntity) &&
            HasComp<CEZMapComponent>(Transform(ent).MapUid))
            args.Cancelled = true;
    }
}
