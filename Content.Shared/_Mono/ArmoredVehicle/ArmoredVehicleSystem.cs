using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared.DoAfter;
using Robust.Shared.GameStates;
using Robust.Shared.Physics.Events;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ArmoredVehicle;

[RegisterComponent, NetworkedComponent]
public sealed partial class ArmoredHullComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ArmoredDriverSeatComponent : Component;

[Serializable, NetSerializable]
public sealed partial class EnterDriverHatchEvent : SimpleDoAfterEvent;

public sealed class ArmoredVehicleSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ArmoredHullComponent, PreventCollideEvent>(OnCollide);
    }

    private void OnCollide(Entity<ArmoredHullComponent> ent, ref PreventCollideEvent args)
    {
        if (TryComp<CEZLevelHighGroundComponent>(args.OtherEntity, out var slope) && slope.Stick &&
            HasComp<CEZMapComponent>(Transform(ent).MapUid))
            args.Cancelled = true;
    }
}
