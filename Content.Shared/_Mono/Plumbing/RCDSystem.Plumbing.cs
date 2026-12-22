using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.Construction.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.Components;
using Content.Shared.PowerCell.Components;
using Content.Shared.RCD.Components;
using Content.Shared.SubFloor;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared.RCD.Systems;

public partial class RCDSystem
{
    [Dependency] private ItemSlotsSystem _plumbingSlots = default!;

    private bool ValidPlumbingDeconstruction(EntityUid uid, EntityUid target, EntityUid user, int cost, bool popMsgs)
    {
        var rpld = HasComp<RpldComponent>(uid);
        if (!TryComp<PlumbingConnectorComponent>(target, out var connector) || !connector.Deployable)
        {
            if (rpld && popMsgs)
                _popup.PopupClient(Loc.GetString("rcd-component-deconstruct-target-not-on-whitelist-message"), uid, user);
            return !rpld;
        }

        if (EntityManager.IsQueuedForDeletion(target))
            return false;

        if (!rpld && connector.Duct != PipeDirection.None && TryComp<SubFloorHideComponent>(target, out var floor) &&
            floor.BlockInteractions && floor.IsUnderCover)
            return false;

        if (rpld && (!TryComp<HandsComponent>(user, out var hands) || hands.ActiveHandEntity != uid))
            return false;

        if (TryComp<PowerCellSlotComponent>(target, out var slot) && _plumbingSlots.GetItemOrNull(target, slot.CellSlotId) != null)
        {
            if (popMsgs)
                _popup.PopupClient(Loc.GetString("plumbing-remove-cell"), uid, user);
            return false;
        }

        if (!_charges.HasInsufficientCharges(uid, cost))
            return true;

        if (popMsgs)
            _popup.PopupClient(Loc.GetString("rcd-component-insufficient-ammo-message"), uid, user);
        return false;
    }

    private bool ValidPlumbingPlacement(EntityUid uid, RCDComponent rcd, MapGridData grid, Direction direction)
    {
        if (!HasComp<RpldComponent>(uid))
            return true;

        return direction is Direction.North or Direction.South or Direction.East or Direction.West
            && rcd.CachedPrototype.Prototype is { } id
            && _protoManager.TryIndex<EntityPrototype>(id, out var proto)
            && proto.TryComp<PlumbingConnectorComponent>(out var connector, EntityManager.ComponentFactory)
            && connector.Deployable
            && !OverlapsPlumbing((grid.GridUid, grid.Component), grid.Position, connector.Duct, direction.ToAngle());
    }

    private void OnPlumbingAnchor(Entity<PlumbingConnectorComponent> ent, ref AnchorAttemptEvent args)
    {
        var xform = Transform(ent);
        if (args.Cancelled || !TryComp<MapGridComponent>(xform.GridUid, out var grid))
            return;

        var tile = _mapSystem.TileIndicesFor(xform.GridUid.Value, grid, xform.Coordinates);
        if (!OverlapsPlumbing((xform.GridUid.Value, grid), tile, ent.Comp.Duct, xform.LocalRotation))
            return;

        _popup.PopupClient(Loc.GetString("rcd-component-cannot-build-on-occupied-tile-message"), ent, args.User);
        args.Cancel();
    }

    private bool OverlapsPlumbing(Entity<MapGridComponent> grid, Vector2i tile, PipeDirection duct, Angle angle)
    {
        var rotated = duct.RotatePipeDirection(angle);
        foreach (var other in _mapSystem.GetAnchoredEntities(grid, tile))
        {
            if (!TryComp<PlumbingConnectorComponent>(other, out var connector))
                continue;

            if (duct == PipeDirection.None || connector.Duct == PipeDirection.None ||
                (connector.Duct.RotatePipeDirection(Transform(other).LocalRotation) & rotated) != 0)
                return true;
        }

        return false;
    }
}
