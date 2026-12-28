using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Interaction;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.ShipRepair;

public abstract partial class SharedShipRepairSystem
{
    private List<Entity<MapGridComponent>> _nearbyGrids = new();

    protected bool IsLive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    protected bool CanRepairGrid(EntityUid grid, EntityUid tool)
    {
        return !TryComp<ShipRepairRestrictComponent>(grid, out var restrict)
            || _whitelist.IsWhitelistPass(restrict.ToolWhitelist, tool);
    }

    private bool TryResolveGrid(EntityCoordinates click, out Entity<MapGridComponent> grid, out EntityCoordinates local)
    {
        grid = default;
        local = default;
        var world = _transform.ToMapCoordinates(click);
        if (_map.TryFindGridAt(world, out var uid, out var component)
            && !_map.GetTileRef(uid, component, world).Tile.IsEmpty)
        {
            grid = (uid, component);
            local = _transform.WithEntityId(click, uid);
            return IsLive(uid);
        }

        _nearbyGrids.Clear();
        var bounds = Box2.CenteredAround(world.Position, new Vector2(SharedInteractionSystem.InteractionRange * 2));
        _map.FindGridsIntersecting(world.MapId, bounds, ref _nearbyGrids, approx: true, includeMap: false);
        var bestDistance = float.PositiveInfinity;
        foreach (var candidate in _nearbyGrids)
        {
            if (!IsLive(candidate) || !TryComp<ShipRepairDataComponent>(candidate, out var data))
                continue;

            var coords = _transform.WithEntityId(click, candidate);
            var tile = _map.LocalToTile(candidate, candidate.Comp, coords);
            if (!TryGetChunk(data, tile, out var chunk) || GetStoredTile(chunk, tile, data.ChunkSize) == Tile.Empty.TypeId)
                continue;

            var distance = Vector2.DistanceSquared(coords.Position, _map.TileCenterToVector(candidate, tile));
            if (distance > bestDistance || distance == bestDistance && GetNetEntity(candidate).Id >= GetNetEntity(grid).Id)
                continue;

            bestDistance = distance;
            grid = candidate;
            local = coords;
        }

        return grid.Owner.IsValid();
    }

    protected bool CanPlaceTile(Entity<MapGridComponent> grid, Vector2i indices)
    {
        var center = _map.GridTileToWorldPos(grid, grid.Comp, indices);
        var map = Transform(grid).MapID;
        return !_map.TryFindGridAt(map, center, out var other, out var component) || other == grid.Owner
            || _map.GetTileRef(other, component, new MapCoordinates(center, map)).Tile.IsEmpty;
    }

    private bool CanReachRepairTarget(EntityUid user, Entity<MapGridComponent> grid, Vector2i indices, Vector2 click)
    {
        var location = new EntityCoordinates(grid, click);
        if (_map.LocalToTile(grid, grid.Comp, location) != indices || !CanPlaceTile(grid, indices))
            return false;

        var center = _map.GridTileToLocal(grid, grid.Comp, indices);
        bool OnTarget(EntityUid uid) => _map.IsAnchored(grid, indices, uid);
        return _interaction.InRangeUnobstructed(user, location, predicate: OnTarget)
            && _interaction.InRangeUnobstructed(user, center, predicate: OnTarget);
    }

    public bool IsInstalled(EntityUid grid, ShipRepairEntitySpecifier spec)
    {
        return TryGetEntity(spec.OriginalEntity, out var uid) && IsInstalled(grid, spec, uid.Value);
    }

    private bool IsInstalled(EntityUid grid, ShipRepairEntitySpecifier spec, EntityUid uid)
    {
        if (!IsLive(uid))
            return false;

        var xform = Transform(uid);
        return xform.Anchored && xform.ParentUid == grid
            && Vector2.DistanceSquared(xform.LocalPosition, spec.LocalPosition) <= 0.01f * 0.01f;
    }

    protected bool CanReinstate(ShipRepairEntitySpecifier spec, out EntityUid? remove)
    {
        remove = null;
        if (!TryGetEntity(spec.OriginalEntity, out var original) || !IsLive(original.Value))
            return true;

        var ev = new ShipRepairReinstateQueryEvent(true);
        RaiseLocalEvent(original.Value, ref ev);
        if (ev.Handled)
            return ev.Repairable;

        var xform = Transform(original.Value);
        if (!ev.Repairable || xform.GridUid != null || xform.MapUid == null || xform.ParentUid != xform.MapUid)
            return false;

        remove = original;
        return true;
    }

    protected bool TryGetPrototype(ShipRepairDataComponent data, ShipRepairEntitySpecifier spec,
        [NotNullWhen(true)] out EntityPrototype? proto)
    {
        proto = null;
        return (uint)spec.ProtoIndex < (uint)data.EntityPalette.Count
            && _proto.TryIndex(data.EntityPalette[spec.ProtoIndex], out proto) && !proto.Abstract;
    }

    protected bool CanRepairPrototype(EntityUid tool, EntityPrototype proto)
    {
        return !proto.TryComp<ShipRepairableRestrictComponent>(out var restrict, Factory)
            || _whitelist.IsWhitelistPass(restrict.ToolWhitelist, tool);
    }

    protected bool HasConflict(Entity<MapGridComponent> grid, Vector2i indices, ShipRepairChunk chunk,
        ShipRepairEntitySpecifier spec, EntityPrototype proto)
    {
        proto.TryComp<FixturesComponent>(out var fixtures, Factory);
        proto.TryComp<HardpointComponent>(out var mount, Factory);
        foreach (var uid in _map.GetAnchoredEntities(grid, indices))
        {
            if (!IsLive(uid))
                continue;

            var meta = MetaData(uid);
            if (meta.NetEntity == spec.OriginalEntity)
                continue;
            if (TryComp<TemporaryHullSealComponent>(uid, out var seal) && seal.OriginalIndex == spec.ProtoIndex &&
                TryComp<ShipRepairDataComponent>(grid, out var data) && data.Revision == seal.Revision)
                continue;

            if (mount != null && TryComp<HardpointAnchorableOnlyComponent>(uid, out var gun))
            {
                if (!SharedHardpointSystem.CanLinkGun(mount, gun))
                    return true;
                continue;
            }

            var same = meta.EntityPrototype?.ID == proto.ID
                || TryComp<ShipRepairableComponent>(uid, out var repairable) && repairable.RepairTo?.Id == proto.ID;
            if (!same && !CollidesWith(uid, fixtures))
                continue;

            var sibling = false;
            foreach (var other in chunk.Entities.Values)
            {
                if (other.OriginalEntity == meta.NetEntity && IsInstalled(grid, other, uid))
                {
                    sibling = true;
                    break;
                }
            }

            if (!sibling)
                return true;
        }

        return false;
    }

    private bool CollidesWith(EntityUid uid, FixturesComponent? fixtures)
    {
        if (fixtures == null || !TryComp<PhysicsComponent>(uid, out var body) || !body.CanCollide || !body.Hard)
            return false;

        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (fixture.Hard && ((fixture.CollisionLayer & body.CollisionMask) != 0
                || (fixture.CollisionMask & body.CollisionLayer) != 0))
                return true;
        }

        return false;
    }

    protected bool HasRequiredMount(EntityUid uid)
    {
        return !TryComp<HardpointAnchorableOnlyComponent>(uid, out var gun) ||
            gun.anchoredTo is { } mount && IsLive(mount) && Transform(mount).Anchored &&
            TryComp<HardpointComponent>(mount, out var hardpoint) && hardpoint.anchoring == uid;
    }

    protected virtual bool PrepareRepair(EntityUid uid, ShipRepairEntitySpecifier spec) => true;

    protected bool TrySpawnRepair(Entity<MapGridComponent> grid, ShipRepairEntitySpecifier spec,
        EntProtoId proto, out EntityUid spawned)
    {
        var coords = new EntityCoordinates(grid, spec.LocalPosition);
        spawned = SpawnAttachedTo(proto, coords, rotation: spec.Rotation);
        if (IsLive(spawned) && PrepareRepair(spawned, spec))
        {
            if (!Transform(spawned).Anchored)
                _transform.AnchorEntity(spawned, coords);

            if (IsInstalled(grid, spec, spawned))
            {
                if (TryComp<ShipRepairableComponent>(spawned, out var repairable))
                    repairable.SnapshotGrid = grid.Owner;
                return true;
            }
        }

        QueueDel(spawned);
        return false;
    }
}
