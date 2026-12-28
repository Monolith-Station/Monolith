using System.Numerics;
using Content.Server._Mono.Sector.Drydock;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Cargo.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Climbing.Components;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Pinpointer;
using Content.Shared.Placeable;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedNavMapSystem _navMap = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private DrydockSystem _drydock = default!;

    private sealed record MountView(Guid Id, EntityUid Grid, uint Revision, LoadingRack? Rack, TimeSpan Next,
        StrategicMountRules Rules, List<StrategicUpgradeOffer> Upgrades);
    private Dictionary<(EntityUid, EntityUid), MountView> _mountViews = new();
    private TimeSpan _nextMountUpkeep;
    private StrategicMountRules MountRules => _protos.Index<StrategicSecurityPrototype>(StrategicSecurityPrototype.Outpost).Hardpoints;

    private void InitializeMounts()
    {
        InitializeMachines();
        SubscribeLocalEvent<StrategicHardpointComponent, EntParentChangedMessage>(OnMountMoved);
        SubscribeLocalEvent<StrategicHardpointComponent, AnchorStateChangedEvent>(OnMountAnchor);
    }

    private void OnMountMoved(Entity<StrategicHardpointComponent> ent, ref EntParentChangedMessage args)
    {
        if (Transform(ent).ParentUid != ent.Comp.Grid && !TerminatingOrDeleted(ent))
            QueueDel(ent);
    }

    private void OnMountAnchor(Entity<StrategicHardpointComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored && !args.Reanchoring && !TerminatingOrDeleted(ent))
            QueueDel(ent);
    }

    private void TickMountUpkeep()
    {
        if (_timing.CurTime < _nextMountUpkeep)
            return;
        var first = _nextMountUpkeep == TimeSpan.Zero;
        _nextMountUpkeep = _timing.CurTime + TimeSpan.FromHours(1);
        if (first || MountRules.HourlyUpkeep <= 0)
            return;

        var query = EntityQueryEnumerator<StrategicHardpointComponent>();
        while (query.MoveNext(out var mount))
        {
            if (!TryComp<StrategicOutpostComponent>(mount.Grid, out var outpost) ||
                outpost.Control != SectorControl.Controlled || outpost.Balance <= 0)
                continue;
            outpost.Balance = Math.Max(0, outpost.Balance - MountRules.HourlyUpkeep);
            Dirty(mount.Grid, outpost);
        }
    }

    private void OnMountRequest(Entity<StrategicControlTerminalComponent> ent, ref StrategicMountRequest args)
    {
        var actor = args.Actor;
        var key = (ent.Owner, actor);
        if (_mountViews.TryGetValue(key, out var view) && view.Next > _timing.CurTime ||
            !TryRequireIdleOwner(ent.Owner, actor, out var grid, out var outpost) ||
            !TryComp<MapGridComponent>(grid, out var mapGrid) || mapGrid.TileSize != 1)
            return;

        var rules = MountRules;
        var layout = Survey((grid, mapGrid), outpost, args.Tile, out var available);
        var stock = TryComp<DrydockComponent>(grid, out var dock) ? _drydock.GetGunStocks(grid, dock, actor).Company : null;
        var rack = stock == null ? null : _drydock.GetRack(stock);
        if (args.View != Guid.Empty)
        {
            string? error = "strategic-mount-stale";
            if (view != null && view.Id == args.View && view.Grid == grid && view.Revision == outpost.ControlRevision &&
                ReferenceEquals(view.Rules, rules))
            {
                if (args.Upgrade >= 0)
                {
                    if (args.Upgrade < layout.Upgrades.Count && args.Upgrade < view.Upgrades.Count &&
                        layout.Upgrades[args.Upgrade] == view.Upgrades[args.Upgrade])
                        error = ChangeUpgrade(grid, outpost, actor, layout, args.Upgrade, args.Remove);
                }
                else if (args.Machine >= 0 || args.Source != null)
                {
                    error = args.Machine >= 0
                        ? PlaceMachine((grid, mapGrid), outpost, actor, layout, args)
                        : MoveHardpoint((grid, mapGrid), layout, actor, args.Source!.Value, args.Tile);
                    if (error == null)
                        layout = Survey((grid, mapGrid), outpost, args.Tile, out _);
                }
                else if (args.Gun < 0)
                    error = PlaceMount((grid, mapGrid), outpost, actor, rules, layout, args);
                else if (stock != null && rack != null && ReferenceEquals(view.Rack, rack) &&
                         available is { } target && _drydock.TryMountStoredGun(grid, stock, rack, args.Gun, target.Mount))
                {
                    layout.Slots[target.Slot] = layout.Slots[target.Slot] with { Available = false };
                    rack = _drydock.GetRack(stock);
                    error = null;
                }
            }
            if (error != null)
                _popup.PopupEntity(Loc.GetString(error), ent.Owner, actor);
        }

        if (rack != null && _drydock.GunLabels(rack) is { } labels)
        {
            for (var i = 0; i < labels.Count; i++)
                layout.Guns.Add(new StrategicMountGun(rack.Guns[i].Proto, labels[i]));
        }
        layout.Terminal = _map.TileIndicesFor((grid, mapGrid), Transform(ent).Coordinates);
        layout.Balance = outpost.Balance;
        layout.View = Guid.NewGuid();
        _mountViews[key] = new(layout.View, grid, outpost.ControlRevision, rack,
            _timing.CurTime + TimeSpan.FromMilliseconds(300), rules, layout.Upgrades);
        _ui.ServerSendUiMessage(ent.Owner, StrategicControlUiKey.Key, layout, actor);
    }

    internal StrategicMountLayout Survey(Entity<MapGridComponent> grid, StrategicOutpostComponent outpost, Vector2i selected,
        out (EntityUid Mount, int Slot)? available)
    {
        var rules = MountRules;
        var result = new StrategicMountLayout();
        SurveyMachines(outpost, rules, result);
        SurveyUpgrades(grid, outpost, result);
        available = null;
        TryComp<GridAtmosphereComponent>(grid, out var atmos);
        foreach (var tile in _map.GetAllTiles(grid, grid.Comp))
        {
            var pos = tile.GridIndices;
            var key = StrategicMountLayout.Chunk(pos);
            var bit = StrategicMountLayout.Bit(pos);
            var chunk = result.Chunks.GetValueOrDefault(key);
            chunk.Floor |= bit;
            var def = (ContentTileDefinition) _tiles[tile.Tile.TypeId];
            if (!def.MapAtmosphere && atmos != null &&
                _atmos.GetTileMixture((grid.Owner, atmos, null), null, pos)?.Pressure > rules.Pressure)
                result.Capacity++;

            var table = false;
            foreach (var uid in _map.GetAnchoredEntities(grid, pos))
            {
                if (TryComp<HardpointComponent>(uid, out var point) && MetaData(uid).EntityPrototype is { } proto)
                {
                    var owned = TryComp<StrategicHardpointComponent>(uid, out var mount) && mount.Grid == grid.Owner;
                    if (owned)
                        result.Used += rules.Cost(point).Points;
                    var empty = owned && point.anchoring == null && !EntityManager.IsQueuedForDeletion(uid);
                    if (empty && pos == selected)
                        available = (uid, result.Slots.Count);
                    result.Slots.Add(new(pos, proto.ID, empty));
                }
                else if (TryComp<StrategicMachineComponent>(uid, out var machine))
                {
                    chunk.Blocked |= bit;
                    if (machine.MenuOnly && machine.Grid == grid.Owner && !EntityManager.IsQueuedForDeletion(uid) &&
                        MetaData(uid).EntityPrototype is { } model && result.Machines.Find(m => m.Prototype == model.ID) is { } offer)
                        result.Sites.Add(new(pos, offer.Index, Rotation(Transform(uid))));
                }
                else if (HasComp<StrategicResourcePadComponent>(uid) || HasComp<CargoPalletComponent>(uid) ||
                         HasComp<HardpointAnchorableOnlyComponent>(uid) || TryComp<PhysicsComponent>(uid, out var body) && body.CanCollide)
                {
                    if (!table && (chunk.Blocked & bit) == 0 && IsTableSurface(uid))
                    {
                        table = true;
                        continue;
                    }
                    chunk.Blocked |= bit;
                    if (_navMap.GetEntityType(uid) == NavMapChunkType.Wall)
                        chunk.Walls |= bit;
                }
            }
            if (table && (chunk.Blocked & bit) == 0)
            {
                result.Tables.Add(pos);
                chunk.Blocked |= bit;
            }
            result.Chunks[key] = chunk;
        }
        return result;
    }

    private bool IsTableSurface(EntityUid uid) =>
        TryComp<PlaceableSurfaceComponent>(uid, out var surface) && surface.IsPlaceable && HasComp<ClimbableComponent>(uid) &&
        TryComp<PhysicsComponent>(uid, out var body) && (body.CollisionLayer & (int) CollisionGroup.TableLayer) != 0 &&
        (body.CollisionLayer & (int) CollisionGroup.TabletopMachineMask) == 0 &&
        (body.CollisionMask & (int) CollisionGroup.TabletopMachineLayer) == 0;

    internal bool MountObstructed(Entity<MapGridComponent> grid, Vector2i tile) => Obstructed(grid, tile, Vector2i.One, null);

    private bool Obstructed(Entity<MapGridComponent> grid, Vector2i min, Vector2i size, EntityUid? ignore)
    {
        var local = (Vector2) min + (Vector2) size / 2;
        var center = _transform.ToMapCoordinates(new EntityCoordinates(grid, local));
        var angle = _transform.GetWorldRotation(grid.Owner);
        var bounds = Box2.CenteredAround(center.Position, size);
        var blocked = false;
        _map.FindGridsIntersecting(center.MapId, new Box2Rotated(bounds, angle, center.Position), (uid, _) =>
        {
            blocked = uid != grid.Owner;
            return !blocked;
        }, approx: false, includeMap: false);
        if (blocked)
            return true;

        var interior = new Box2Rotated(bounds.Enlarged(-0.03f), angle, center.Position);
        foreach (var uid in _lookup.GetEntitiesIntersecting(center.MapId, interior, LookupFlags.Static | LookupFlags.Dynamic))
        {
            if (uid != grid.Owner && uid != ignore && !HasComp<ShipShieldComponent>(uid))
                return true;
        }
        return false;
    }

    private string? PlaceMount(Entity<MapGridComponent> grid, StrategicOutpostComponent outpost, EntityUid actor,
        StrategicMountRules rules, StrategicMountLayout layout, StrategicMountRequest request)
    {
        if ((uint) request.Mount >= rules.Mounts.Count ||
            !_protos.TryIndex(rules.Mounts[request.Mount], out var proto) ||
            !proto.TryComp<HardpointComponent>(out var point, Factory) || point.CompatibleSizes == weaponSizes.Superheavy)
            return "strategic-mount-stale";
        var pos = request.Tile;
        if (layout.Blocker(pos, rules.Spacing) is { } error)
            return error;
        var (points, price) = rules.Cost(point);
        if (layout.Used + points > layout.Capacity)
            return "strategic-mount-budget";
        if (outpost.Balance < price)
            return "strategic-control-insufficient";

        if (MountObstructed(grid, pos))
            return "strategic-mount-obstructed-tile";

        var extending = !layout.HasFloor(pos);
        var hull = new Tile(_tiles["FloorHullReinforced"].TileId);
        var installed = false;
        EntityUid? pending = null;
        try
        {
            if (extending)
                _map.SetTile(grid, pos, hull);
            var uid = SpawnAttachedTo(proto.ID, _map.GridTileToLocal(grid, grid.Comp, pos));
            pending = uid;
            if (!Transform(uid).Anchored || Transform(uid).GridUid != grid.Owner)
                return "strategic-mount-blocked";
            AddComp<StrategicHardpointComponent>(uid).Grid = grid.Owner;
            RemComp<ShipRepairableComponent>(uid);
            if (!extending)
                _map.SetTile(grid, pos, hull);
            installed = true;
        }
        finally
        {
            if (!installed)
            {
                if (pending is { } failed)
                    Del(failed);
                if (extending)
                    _map.SetTile(grid, pos, Tile.Empty);
            }
        }
        if (extending)
        {
            var key = StrategicMountLayout.Chunk(pos);
            var chunk = layout.Chunks.GetValueOrDefault(key);
            chunk.Floor |= StrategicMountLayout.Bit(pos);
            layout.Chunks[key] = chunk;
        }
        layout.Used += points;
        layout.Slots.Add(new(pos, proto.ID, true));
        outpost.Balance -= price;
        Dirty(grid, outpost);
        Log.Info($"{ToPrettyString(actor)} installed {proto.ID} at {pos} on {ToPrettyString(grid)} for {price}.");
        return null;
    }
}
