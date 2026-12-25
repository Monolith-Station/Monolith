using Content.Shared._Mono.Sector.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.UserInterface;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    private void InitializeMoving()
    {
        SubscribeLocalEvent<StrategicMovableEquipmentComponent, UnanchorAttemptEvent>(OnUnanchorEquipment);
        SubscribeLocalEvent<StrategicMovableEquipmentComponent, AnchorAttemptEvent>(OnAnchorEquipment);
        SubscribeLocalEvent<StrategicMovableEquipmentComponent, AnchorStateChangedEvent>(OnEquipmentAnchorChanged);
        SubscribeLocalEvent<StrategicMovableEquipmentComponent, PullAttemptEvent>(OnPullEquipment);
        SubscribeLocalEvent<StrategicMovableEquipmentComponent, ActivatableUIOpenAttemptEvent>(OnOpenEquipment);
    }

    public bool EquipmentInService(EntityUid uid, TransformComponent xform) =>
        xform.Anchored || !HasComp<StrategicMovableEquipmentComponent>(uid);

    private bool CanMoveEquipment(Entity<StrategicMovableEquipmentComponent> ent, EntityUid user)
    {
        var grid = ent.Comp.HomeGrid ?? Transform(ent).GridUid;
        return grid is { } home && TryComp(home, out StrategicOutpostComponent? outpost) &&
            outpost.Owner is { } owner && TryGetActorCompany(user, out var company) && owner == company &&
            _replacements.MatchesSite(ent, home);
    }

    private void OnUnanchorEquipment(Entity<StrategicMovableEquipmentComponent> ent, ref UnanchorAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (!CanMoveEquipment(ent, args.User))
        {
            args.Cancel();
            _popup.PopupEntity(Loc.GetString("strategic-equipment-move-not-owner"), ent, args.User);
        }
        else if (CompOrNull<StrategicOutpostComponent>(Transform(ent).GridUid)?.ClaimStart != null)
        {
            args.Cancel();
            _popup.PopupEntity(Loc.GetString("strategic-control-busy"), ent, args.User);
        }
    }

    private void OnAnchorEquipment(Entity<StrategicMovableEquipmentComponent> ent, ref AnchorAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        var grid = Transform(ent).GridUid;
        if (grid is not { } target || (ent.Comp.HomeGrid is { } home && home != target) || !_replacements.MatchesSite(ent, target))
        {
            args.Cancel();
            _popup.PopupEntity(Loc.GetString("strategic-equipment-move-wrong-site"), ent, args.User);
        }
        else if (!CanMoveEquipment(ent, args.User))
        {
            args.Cancel();
            _popup.PopupEntity(Loc.GetString("strategic-equipment-move-not-owner"), ent, args.User);
        }
    }

    private void OnEquipmentAnchorChanged(Entity<StrategicMovableEquipmentComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (args.Anchored)
        {
            ent.Comp.HomeGrid = null;
            return;
        }

        ent.Comp.HomeGrid ??= Transform(ent).GridUid;
        if (TryComp(ent, out StrategicIoMachineComponent? machine))
            machine.NextTick = TimeSpan.Zero;
        _ui.CloseUis(ent.Owner);
    }

    private void OnPullEquipment(Entity<StrategicMovableEquipmentComponent> ent, ref PullAttemptEvent args)
    {
        if (args.Cancelled || CanMoveEquipment(ent, args.PullerUid))
            return;

        args.Cancelled = true;
        _popup.PopupEntity(Loc.GetString("strategic-equipment-move-not-owner"), ent, args.PullerUid);
    }

    private void OnOpenEquipment(Entity<StrategicMovableEquipmentComponent> ent, ref ActivatableUIOpenAttemptEvent args)
    {
        if (args.Cancelled || Transform(ent).Anchored)
            return;

        args.Cancel();
        _popup.PopupEntity(Loc.GetString("strategic-equipment-unbolted"), ent, args.User);
    }
}
