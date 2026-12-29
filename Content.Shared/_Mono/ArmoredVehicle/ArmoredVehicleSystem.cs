using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared.Actions;
using Content.Shared.DoAfter;
using Content.Shared.Movement.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Physics.Events;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ArmoredVehicle;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ArmoredHullComponent : Component
{
    [AutoNetworkedField] public bool EngineRunning;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class VehicleRampComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ArmoredDriverSeatComponent : Component;

[Serializable, NetSerializable]
public sealed partial class EnterDriverHatchEvent : SimpleDoAfterEvent;

public sealed partial class ToggleVehicleCabinViewEvent : InstantActionEvent;

public sealed class ArmoredVehicleSystem : EntitySystem
{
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
