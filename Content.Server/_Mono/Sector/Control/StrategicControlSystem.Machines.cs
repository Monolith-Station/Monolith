using System.Linq;
using Content.Server._Mono.Sector.Depot;
using Content.Server._NF.CrateMachine;
using Content.Server._NF.Tools.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._NF.CrateMachine.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Database;
using Content.Shared.Rotatable;
using Content.Shared.UserInterface;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    private void InitializeMachines()
    {
        SubscribeLocalEvent<StrategicMachineComponent, EntParentChangedMessage>(OnMachineMoved);
        SubscribeLocalEvent<StrategicMachineComponent, AnchorStateChangedEvent>(OnMachineAnchor);
        SubscribeLocalEvent<StrategicMachineComponent, ActivatableUIOpenAttemptEvent>(OnMachineOpen);
        SubscribeLocalEvent<StrategicMachineComponent, ShipRepairStoreQueryEvent>(OnMachineStore);
        SubscribeLocalEvent<StrategicHardpointComponent, UnanchorAttemptEvent>((_, _, args) => args.Cancel());
    }

    private void OnMachineMoved(Entity<StrategicMachineComponent> ent, ref EntParentChangedMessage args)
    {
        if (ent.Comp.Running && !TerminatingOrDeleted(ent) && Transform(ent).ParentUid != ent.Comp.Grid)
        {
            _ui.CloseUis(ent.Owner);
            QueueDel(ent);
        }
    }

    private void OnMachineAnchor(Entity<StrategicMachineComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (ent.Comp.MenuOnly && !args.Anchored && !args.Reanchoring && !TerminatingOrDeleted(ent))
            QueueDel(ent);
    }

    private void OnMachineStore(Entity<StrategicMachineComponent> ent, ref ShipRepairStoreQueryEvent args) => args.Repairable = false;

    private void OnMachineOpen(Entity<StrategicMachineComponent> ent, ref ActivatableUIOpenAttemptEvent args)
    {
        if (!MachineInService(ent, args.User))
            args.Cancel();
    }

    internal bool MachineInService(Entity<StrategicMachineComponent> ent, EntityUid user)
    {
        var grid = ent.Comp.Grid;
        return !EntityManager.IsQueuedForDeletion(ent) && Transform(ent) is { Anchored: true } xform &&
               xform.ParentUid == grid && TryComp<StrategicOutpostComponent>(grid, out var site) &&
               (ent.Comp.Company == null || site.Owner?.Id == ent.Comp.Company &&
                   _depot.TryGetActorCompany(user, out var company) && company.Id == ent.Comp.Company);
    }

    private void SurveyMachines(StrategicOutpostComponent site, StrategicMountRules rules, StrategicMountLayout layout)
    {
        layout.ControlSeconds = _depot.ControlSeconds(site);
        for (var i = 0; i < rules.Machines.Count; i++)
        {
            var rule = rules.Machines[i];
            var model = _protos.Index(rule.Model(site.Owner));
            var rotates = rule.Rotatable && (!model.TryComp<TransformComponent>(out var transform, Factory) || !transform.NoLocalRotation);
            layout.Machines.Add(new(i, model.ID, rule.Price, rule.Seconds, rule.Size, rotates));
        }
    }

    private static int Rotation(TransformComponent transform) => (int) Math.Round(transform.LocalRotation.Theta / (Math.PI / 2)) & 3;

    internal string? PlaceMachine(Entity<MapGridComponent> grid, StrategicOutpostComponent site, EntityUid actor,
        StrategicMountLayout layout, StrategicMountRequest request)
    {
        if ((uint) request.Machine >= layout.Machines.Count || (uint) request.Rotation > 3)
            return "strategic-mount-stale";
        var offer = layout.Machines[request.Machine];
        var rules = MountRules;
        var rule = rules.Machines[request.Machine];
        var model = rule.Model(site.Owner);
        if (model.Id != offer.Prototype || !offer.Rotatable && request.Rotation != 0)
            return "strategic-mount-stale";
        if (request.Tabletop)
        {
            if (rule.MenuOnly || offer.Size != Vector2i.One || !rules.Tabletops.TryGetValue(model, out var tabletop))
                return "strategic-mount-stale";
            model = tabletop;
        }

        var pos = request.Tile;
        EntityUid? moving = null;
        if (request.Source is { } source)
        {
            if (!rule.MenuOnly || !layout.Sites.Any(s => s.Tile == source && s.Index == offer.Index))
                return "strategic-machine-unavailable";
            foreach (var uid in _map.GetAnchoredEntities(grid, source))
            {
                if (TryComp<StrategicMachineComponent>(uid, out var machine) && machine.Grid == grid.Owner &&
                    machine.MenuOnly && !EntityManager.IsQueuedForDeletion(uid) && MetaData(uid).EntityPrototype?.ID == offer.Prototype)
                {
                    moving = uid;
                    break;
                }
            }
            if (moving == null || source == pos)
                return "strategic-machine-unavailable";
            if (TryComp<CrateMachineComponent>(moving, out var crate) &&
                EntityManager.System<CrateMachineSystem>().IsOccupied(moving.Value, crate))
                return "strategic-machine-busy";
            var attempt = new UnanchorAttemptEvent(actor, EntityUid.Invalid);
            RaiseLocalEvent(moving.Value, attempt);
            if (attempt.Cancelled)
                return "strategic-machine-stop";
        }
        else
        {
            if (_depot.ControlSeconds(site) < offer.RequiredSeconds)
                return "strategic-machine-time";
            if (site.Balance < offer.Price)
                return "strategic-control-insufficient";
        }
        if (layout.MachineBlocker(pos, offer.Size, request.Rotation, request.Source, request.Tabletop) is { } error)
            return error;
        var min = pos + StrategicMountLayout.FootprintMin(offer.Size, request.Rotation);
        var size = StrategicMountLayout.DisplaySize(offer.Size, request.Rotation);
        var ignore = moving;
        if (request.Tabletop && layout.Tables.Contains(pos))
        {
            foreach (var uid in _map.GetAnchoredEntities(grid, pos))
            {
                if (!IsTableSurface(uid))
                    continue;
                ignore = uid;
                break;
            }
        }
        if (Obstructed(grid, min, size, ignore))
            return "strategic-mount-obstructed-tile";

        var rotation = Angle.FromDegrees(90 * request.Rotation);
        if (moving is { } existing)
        {
            if (!Relocate(grid, existing, pos, rotation))
                return "strategic-machine-unavailable";
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} moved {ToPrettyString(existing)} to {pos} on {ToPrettyString(grid)}.");
            return null;
        }

        var installed = false;
        var placed = SpawnAttachedTo(model, _map.GridTileToLocal(grid, grid.Comp, pos), rotation: rotation);
        try
        {
            var xform = Transform(placed);
            if (!xform.Anchored || xform.ParentUid != grid.Owner || EntityManager.IsQueuedForDeletion(placed))
                return "strategic-mount-blocked";
            var binding = AddComp<StrategicMachineComponent>(placed);
            binding.Grid = grid.Owner;
            binding.MenuOnly = rule.MenuOnly;
            if (rule.CompanyModels != null && rule.Prototype.Id != offer.Prototype)
                binding.Company = site.Owner?.Id;
            RemComp<ShipRepairableComponent>(placed);
            if (rule.MenuOnly)
            {
                RemComp<RotatableComponent>(placed);
                RemComp<AnchorableComponent>(placed);
            }
            else if (!HasComp<StrategicMovableEquipmentComponent>(placed))
            {
                EntityManager.AddComponents(placed, rules.Movable);
                if (TryComp<DisableToolUseComponent>(placed, out var tools))
                    tools.Anchoring = false;
            }
            installed = true;
        }
        finally
        {
            if (!installed)
                Del(placed);
        }
        site.Balance -= offer.Price;
        Dirty(grid, site);
        _audit.Add(LogType.Action, $"{ToPrettyString(actor)} installed {model} at {pos} on {ToPrettyString(grid)} for {offer.Price}.");
        return null;
    }

    private bool Relocate(Entity<MapGridComponent> grid, EntityUid uid, Vector2i pos, Angle rotation)
    {
        var transform = Transform(uid);
        var oldTile = _map.TileIndicesFor(grid, transform.Coordinates);
        var oldRotation = transform.LocalRotation;
        _ui.CloseUis(uid);
        _transform.Unanchor(uid, transform, setPhysics: false, reanchoring: true);
        _transform.SetLocalRotation(uid, rotation, transform);
        if (_transform.AnchorEntity((uid, transform, null), grid, pos))
            return true;
        _transform.SetLocalRotation(uid, oldRotation, transform);
        _transform.AnchorEntity((uid, transform, null), grid, oldTile);
        return false;
    }

    internal string? MoveHardpoint(Entity<MapGridComponent> grid, StrategicMountLayout layout, EntityUid actor,
        Vector2i source, Vector2i pos)
    {
        if (source == pos || !layout.Slots.Any(s => s.Tile == source && s.Available))
            return "strategic-mount-blocked";
        if (layout.Blocker(pos, MountRules.Spacing, source) is { } error)
            return error;
        if (MountObstructed(grid, pos))
            return "strategic-mount-obstructed-tile";
        foreach (var uid in _map.GetAnchoredEntities(grid, source))
        {
            if (!TryComp<StrategicHardpointComponent>(uid, out var binding) || binding.Grid != grid.Owner ||
                !TryComp<HardpointComponent>(uid, out var mount) || mount.anchoring != null || EntityManager.IsQueuedForDeletion(uid))
                continue;
            if (!Relocate(grid, uid, pos, Transform(uid).LocalRotation))
                return "strategic-mount-blocked";
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} moved {ToPrettyString(uid)} to {pos} on {ToPrettyString(grid)}.");
            return null;
        }
        return "strategic-mount-stale";
    }
}
