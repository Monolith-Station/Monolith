using System.Numerics;
using Content.Server._Mono.Sector.Drydock;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Maps;
using Content.Shared.Pinpointer;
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

    private sealed record MountView(Guid Id, EntityUid Grid, uint Revision, LoadingRack? Rack, TimeSpan Next);
    private Dictionary<(EntityUid, EntityUid), MountView> _mountViews = new();
    private TimeSpan _nextMountUpkeep;
    private StrategicMountRules MountRules => _protos.Index<StrategicSecurityPrototype>(StrategicSecurityPrototype.Outpost).Hardpoints;

    private void InitializeMounts()
    {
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
        var layout = Survey((grid, mapGrid), rules, args.Tile, out var available);
        var stock = TryComp<DrydockComponent>(grid, out var dock) ? _drydock.GetGunStocks(grid, dock, actor).Company : null;
        var rack = stock == null ? null : _drydock.GetRack(stock);
        if (args.View != Guid.Empty)
        {
            string? error = "strategic-mount-stale";
            if (view != null && view.Id == args.View && view.Grid == grid && view.Revision == outpost.OwnershipRevision)
            {
                if (args.Gun < 0)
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
        _mountViews[key] = new(layout.View, grid, outpost.OwnershipRevision, rack, _timing.CurTime + TimeSpan.FromMilliseconds(300));
        _ui.ServerSendUiMessage(ent.Owner, StrategicControlUiKey.Key, layout, actor);
    }

    private StrategicMountLayout Survey(Entity<MapGridComponent> grid, StrategicMountRules rules, Vector2i selected,
        out (EntityUid Mount, int Slot)? available)
    {
        var result = new StrategicMountLayout();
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
                else if (HasComp<HardpointAnchorableOnlyComponent>(uid) || TryComp<PhysicsComponent>(uid, out var body) && body.CanCollide)
                {
                    chunk.Blocked |= bit;
                    if (_navMap.GetEntityType(uid) == NavMapChunkType.Wall)
                        chunk.Walls |= bit;
                }
            }
            result.Chunks[key] = chunk;
        }
        return result;
    }

    internal bool MountObstructed(Entity<MapGridComponent> grid, Vector2i tile)
    {
        var center = _map.GridTileToWorld(grid, grid.Comp, tile);
        var angle = _transform.GetWorldRotation(grid.Owner);
        var bounds = Box2.CenteredAround(center.Position, Vector2.One);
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
            if (uid != grid.Owner && !HasComp<ShipShieldComponent>(uid))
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
