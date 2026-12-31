using System.Numerics;
using Content.Server._Mono.Drone.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Drone.EntitySystems;

public sealed partial class DroneBerthingSystem
{
    private static Vector2i[] RouteSteps =
    [
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
        new(1, 1), new(-1, 1), new(1, -1), new(-1, -1),
    ];

    private bool TryBuildRoute(EntityUid drone, EntityUid carrier, EntityUid portUid, Angle angle,
        Vector2 berth, float stagingDistance, out Vector2 staging, out List<Vector2> route)
    {
        route = [];
        var port = Transform(portUid);
        var outward = port.LocalRotation.ToWorldVec();
        staging = berth + outward * stagingDistance;
        if (!_docking.IsDockingSegmentClear(drone, carrier, angle, berth, staging))
        {
            var low = Math.Min(stagingDistance, 2f);
            if (!_docking.IsDockingSegmentClear(drone, carrier, angle, berth, berth + outward * low))
                return false;

            var high = stagingDistance;
            for (var i = 0; i < 5; i++)
            {
                var distance = (low + high) * 0.5f;
                if (_docking.IsDockingSegmentClear(drone, carrier, angle, berth, berth + outward * distance))
                    low = distance;
                else
                    high = distance;
            }

            staging = berth + outward * Math.Max(Math.Min(stagingDistance, 2f), low - 0.5f);
        }

        var current = _xform.ToCoordinates(carrier, _xform.GetMapCoordinates(drone)).Position;
        if (TryComp<DroneDockRouteComponent>(portUid, out var configured) && configured.Waypoints.Count != 0)
        {
            foreach (var point in configured.Waypoints)
                route.Add(port.LocalPosition + port.LocalRotation.RotateVec(point));
            return true;
        }

        if (_docking.IsDockingSegmentClear(drone, carrier, angle, current, staging))
            return true;

        if (!TryComp<MapGridComponent>(carrier, out var carrierGrid) || !TryComp<MapGridComponent>(drone, out var droneGrid))
            return false;

        var bounds = carrierGrid.LocalAABB.Enlarged(droneGrid.LocalAABB.Size.Length() + 4f * carrierGrid.TileSize);
        var step = (float) carrierGrid.TileSize;
        var nodes = new PriorityQueue<Vector2i, float>();
        var visited = new Dictionary<Vector2i, (Vector2i Parent, float Cost)> { [Vector2i.Zero] = (Vector2i.Zero, 0f) };
        var closed = new HashSet<Vector2i>();
        nodes.Enqueue(Vector2i.Zero, 0f);
        for (var i = 0; i < 1024 && nodes.TryDequeue(out var node, out _);)
        {
            if (!closed.Add(node))
                continue;
            i++;

            var position = staging + (Vector2) node * step;
            if (node != Vector2i.Zero && _docking.IsDockingSegmentClear(drone, carrier, angle, position, current))
            {
                var lastStep = Vector2i.Zero;
                while (node != Vector2i.Zero)
                {
                    var parent = visited[node].Parent;
                    var nextStep = parent - node;
                    if (nextStep != lastStep)
                        route.Add(staging + (Vector2) node * step);
                    lastStep = nextStep;
                    node = parent;
                }
                return true;
            }

            foreach (var direction in RouteSteps)
            {
                var next = node + direction;
                var nextPosition = staging + (Vector2) next * step;
                var cost = visited[node].Cost + (direction.X != 0 && direction.Y != 0 ? step * MathF.Sqrt(2f) : step);
                if (!bounds.Contains(nextPosition) || closed.Contains(next) ||
                    visited.TryGetValue(next, out var previous) && previous.Cost <= cost ||
                    !_docking.IsDockingSegmentClear(drone, carrier, angle, position, nextPosition))
                    continue;

                visited[next] = (node, cost);
                nodes.Enqueue(next, cost + Vector2.Distance(current, nextPosition));
            }
        }

        return false;
    }
}
