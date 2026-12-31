using System.Numerics;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server.DeviceNetwork.Systems;
using Content.Shared._Crescent.DroneControl;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;


namespace Content.Server._Mono.Drone.EntitySystems;

public sealed partial class DroneFireSafetySystem : EntitySystem
{
    [Dependency] private DeviceListSystem _devices = default!;
    [Dependency] private TargetSeekingSystem _seeking = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private List<Entity<MapGridComponent>> _grids = new();

    public bool IsFriendly(EntityUid console, EntityUid droneGrid, EntityUid candidate)
    {
        if (!TryComp<TransformComponent>(console, out var xform))
            return false;

        var carrier = xform.GridUid;
        if (candidate == droneGrid || candidate == carrier)
            return true;

        var candidateCompany = _seeking.GetGridCompany(candidate);
        if (candidateCompany is { } company &&
            (_seeking.GetGridCompany(droneGrid) == company || carrier is { } home && _seeking.GetGridCompany(home) == company))
            return true;

        foreach (var device in _devices.GetAllDevices(console))
        {
            if (HasComp<DroneControlComponent>(device) && TryComp<TransformComponent>(device, out var linked) && linked.GridUid == candidate)
                return true;
        }
        return false;
    }

    public bool IsFriendlyInFireLine(EntityUid console, EntityUid droneGrid, MapCoordinates muzzle, MapCoordinates aim)
    {
        var delta = aim.Position - muzzle.Position;
        var distance = delta.Length();
        if (!float.IsFinite(distance) || distance <= 0.01f)
            return true;

        _grids.Clear();
        var worldBounds = Box2.Union(muzzle.Position, aim.Position).Enlarged(0.01f);
        _map.FindGridsIntersecting(muzzle.MapId, worldBounds, ref _grids, approx: true, includeMap: false);
        foreach (var grid in _grids)
        {
            if (grid.Owner == droneGrid || !IsFriendly(console, droneGrid, grid))
                continue;

            var (_, _, inverse) = _transform.GetWorldPositionRotationInvMatrix(grid.Owner);
            var start = Vector2.Transform(muzzle.Position, inverse);
            var end = Vector2.Transform(aim.Position, inverse);
            var ray = new Ray(start, (end - start) / distance);
            var tiles = _map.GetLocalTilesIntersecting(grid.Owner, grid.Comp, Box2.Union(start, end).Enlarged(0.01f));
            var size = grid.Comp.TileSize;
            while (tiles.MoveNext(out var tile))
            {
                var corner = (Vector2) tile.GridIndices * size;
                var cell = new Box2(corner, corner + new Vector2(size));
                if (cell.Contains(start) || ray.Intersects(cell, out var hit, out _) && hit <= distance)
                    return true;
            }
        }
        return false;
    }
}
