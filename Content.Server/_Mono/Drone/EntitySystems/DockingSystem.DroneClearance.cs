using System.Numerics;
using Content.Shared._Mono.Hangars;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using PhysicsTransform = Robust.Shared.Physics.Transform;

namespace Content.Server.Shuttles.Systems;

public sealed partial class DockingSystem
{
    public bool IsDockingSegmentClear(EntityUid shuttle, EntityUid carrier, Angle angle, Vector2 start, Vector2 end)
    {
        return _gridQuery.TryComp(carrier, out var grid) && TryComp<FixturesComponent>(shuttle, out var fixtures) &&
            IsHullSweepClear((carrier, grid), fixtures, new Transform(start, angle), end - start, HasComp<MapComponent>(carrier));
    }

    private bool IsHullSweepClear(Entity<MapGridComponent> grid, FixturesComponent fixtures, Transform pose, Vector2 movement, bool isMap)
    {
        var deckTile = !isMap && HasComp<HangarDeckComponent>(grid) &&
            _tileDefinitions.TryGetDefinition(HangarDeckSystem.DeckTileId, out var deck) ? deck.TileId : -1;
        Span<Vector2> points = stackalloc Vector2[PhysicsConstants.MaxPolygonVertices];
        var tileSize = grid.Comp.TileSize;

        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard || fixture.Shape is not PolygonShape polygon || polygon.VertexCount < 3)
                continue;

            var bounds = polygon.ComputeAABB(pose, 0);
            var sweepBounds = bounds.Union(bounds.Translated(movement));
            if (!sweepBounds.Intersects(grid.Comp.LocalAABB))
                continue;
            sweepBounds = sweepBounds.Intersect(grid.Comp.LocalAABB);
            for (var i = 0; i < polygon.VertexCount; i++)
                points[i] = PhysicsTransform.Mul(pose, polygon.Vertices[i]);

            var tiles = _mapSystem.GetLocalTilesIntersecting(grid.Owner, grid.Comp, sweepBounds);
            while (tiles.MoveNext(out var tile))
            {
                var tileCenter = ((Vector2) tile.GridIndices + new Vector2(0.5f)) * tileSize;
                if (!TouchesDuringSweep(points[..polygon.VertexCount], movement, tileCenter, tileSize * 0.5f))
                    continue;

                if (!isMap && tile.Tile.TypeId != deckTile ||
                    (isMap || deckTile >= 0) && _hangars.HasSolidAnchor(grid, tile.GridIndices, requireMovementBlock: !isMap))
                    return false;
            }
        }

        return true;
    }

    private static bool TouchesDuringSweep(ReadOnlySpan<Vector2> points, Vector2 movement, Vector2 tileCenter, float halfTile)
    {
        var enter = 0f;
        var exit = 1f;
        var previous = points[^1];
        foreach (var point in points)
        {
            var edge = point - previous;
            previous = point;
            if (edge.LengthSquared() <= 0.000001f)
                continue;

            var axis = Vector2.Normalize(new Vector2(-edge.Y, edge.X));
            if (!OverlapOnAxis(points, movement, tileCenter, halfTile, axis, ref enter, ref exit))
                return false;
        }

        return OverlapOnAxis(points, movement, tileCenter, halfTile, Vector2.UnitX, ref enter, ref exit) &&
            OverlapOnAxis(points, movement, tileCenter, halfTile, Vector2.UnitY, ref enter, ref exit);
    }

    private static bool OverlapOnAxis(ReadOnlySpan<Vector2> points, Vector2 movement, Vector2 tileCenter, float halfTile,
        Vector2 axis, ref float enter, ref float exit)
    {
        var min = float.PositiveInfinity;
        var max = float.NegativeInfinity;
        foreach (var point in points)
        {
            var projection = Vector2.Dot(point - tileCenter, axis);
            min = Math.Min(min, projection);
            max = Math.Max(max, projection);
        }

        var limit = (MathF.Abs(axis.X) + MathF.Abs(axis.Y)) * halfTile - 0.01f;
        var speed = Vector2.Dot(movement, axis);
        if (MathF.Abs(speed) < 0.000001f)
            return min < limit && max > -limit;

        var a = (-limit - max) / speed;
        var b = (limit - min) / speed;
        enter = Math.Max(enter, Math.Min(a, b));
        exit = Math.Min(exit, Math.Max(a, b));
        return enter < exit;
    }
}
