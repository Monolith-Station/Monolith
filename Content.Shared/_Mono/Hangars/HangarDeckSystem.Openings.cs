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
                if (x < area.Right && _maps.GetTileRef(grid, new Vector2i(x, y)).Tile.TypeId != deck)
                    continue;

                if (x > start)
                    runs.Add(new Box2(start, y, x, y + 1));
                start = x + 1;
            }
        }
        return runs;
    }

    private bool ClearsOpening(EntityUid uid, HangarDeckComponent deck, Fixture fixture, Fixture other)
    {
        if (!deck.Split.TryGetValue(fixture, out var runs) || other.Shape is not PolygonShape { VertexCount: 4 } shape)
            return false;

        var relative = PhysicsTransform.InvMulTransforms(_physics.GetPhysicsTransform(uid),
            _physics.GetPhysicsTransform(other.Owner));
        if (TryComp<HangarDeckComponent>(other.Owner, out var otherDeck) &&
            otherDeck.Split.TryGetValue(other, out var otherRuns))
        {
            foreach (var box in otherRuns)
            {
                if (HitsHull(runs, box, relative))
                    return false;
            }
            return true;
        }

        return !HitsHull(runs, shape.ComputeAABB(PhysicsTransform.Empty, 0), relative);
    }

    private static bool HitsHull(List<Box2> runs, Box2 box, PhysicsTransform relative)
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
            if (MathF.Abs(offset.X) >= projected.X + extent.X || MathF.Abs(offset.Y) >= projected.Y + extent.Y)
                continue;

            if (MathF.Abs(Vector2.Dot(offset, axis)) < half.X + Vector2.Dot(extent, Vector2.Abs(axis)) &&
                MathF.Abs(Vector2.Dot(offset, normal)) < half.Y + Vector2.Dot(extent, Vector2.Abs(normal)))
                return true;
        }
        return false;
    }
}
