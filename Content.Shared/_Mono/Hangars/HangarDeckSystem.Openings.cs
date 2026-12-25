using System.Numerics;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Dynamics;
using PhysicsTransform = Robust.Shared.Physics.Transform;

namespace Content.Shared._Mono.Hangars;

public sealed partial class HangarDeckSystem
{
    private List<(EntityUid Grid, HangarDeckComponent Deck, Fixture Our, Fixture Other)> _checkContacts = new();

    private List<Box2> GetSolidRuns(Entity<MapGridComponent> grid, Box2i area, ushort deck)
    {
        var runs = new List<Box2>();
        for (var y = area.Bottom; y < area.Top; y++)
        {
            var start = area.Left;
            for (var x = area.Left; x <= area.Right; x++)
            {
                var index = new Vector2i(x, y);
                if (x < area.Right && (_maps.GetTileRef(grid, index).Tile.TypeId != deck || HasSolidAnchor(grid, index)))
                    continue;

                if (x > start)
                {
                    var merged = false;
                    for (var i = runs.Count - 1; i >= 0; i--)
                    {
                        var previous = runs[i];
                        if (previous.Top != y || previous.Left != start || previous.Right != x)
                            continue;

                        runs[i] = new Box2(start, previous.Bottom, x, y + 1);
                        merged = true;
                        break;
                    }

                    if (!merged)
                        runs.Add(new Box2(start, y, x, y + 1));
                }
                start = x + 1;
            }
        }
        return runs;
    }

    private bool ClearsOpening(EntityUid uid, HangarDeckComponent deck, Fixture fixture, Fixture other)
    {
        if (!deck.Split.TryGetValue(fixture, out var runs) || other.Shape is not PolygonShape { VertexCount: 4 } shape)
            return false;

        var host = _physics.GetPhysicsTransform(uid);
        var relative = PhysicsTransform.InvMulTransforms(host, _physics.GetPhysicsTransform(other.Owner));
        if (TryComp<HangarDeckComponent>(other.Owner, out var otherDeck) &&
            otherDeck.Split.TryGetValue(other, out var otherRuns))
        {
            foreach (var box in otherRuns)
            {
                if (HitsHull(uid, other.Owner, runs, box, host, relative))
                    return false;
            }
            return true;
        }

        return !HitsHull(uid, other.Owner, runs, shape.ComputeAABB(PhysicsTransform.Empty, 0), host, relative);
    }

    private bool HitsHull(EntityUid hangar, EntityUid ship, List<Box2> runs, Box2 box,
        PhysicsTransform host, PhysicsTransform relative)
    {
        var center = PhysicsTransform.Mul(relative, box.Center);
        var axis = new Vector2(relative.Quaternion2D.C, relative.Quaternion2D.S);
        var normal = new Vector2(-axis.Y, axis.X);
        var half = box.Size * 0.5f - new Vector2(PhysicsConstants.LinearSlop);
        var projected = Vector2.Abs(axis) * half.X + Vector2.Abs(normal) * half.Y;
        foreach (var run in runs)
        {
            var offset = center - run.Center;
            var extent = run.Size * 0.5f;
            var overlap = projected + extent - Vector2.Abs(offset);
            if (overlap.X <= 0 || overlap.Y <= 0)
                continue;

            var along = half.X + Vector2.Dot(extent, Vector2.Abs(axis)) - MathF.Abs(Vector2.Dot(offset, axis));
            var across = half.Y + Vector2.Dot(extent, Vector2.Abs(normal)) - MathF.Abs(Vector2.Dot(offset, normal));
            if (along <= 0 || across <= 0)
                continue;

            var exit = overlap.X < overlap.Y ? Vector2.UnitX : Vector2.UnitY;
            if (MathF.Min(along, across) < MathF.Min(overlap.X, overlap.Y))
                exit = along < across ? axis : normal;

            if (Vector2.Dot(offset, exit) < 0)
                exit = -exit;

            var point = run.ClosestPoint(center);
            var relativeVelocity = _physics.GetLinearVelocity(ship, PhysicsTransform.MulT(relative, point)) -
                                   _physics.GetLinearVelocity(hangar, point);
            if (Vector2.Dot(relativeVelocity, PhysicsTransform.Mul(host.Quaternion2D, exit)) <= 0)
                return true;
        }
        return false;
    }
}
