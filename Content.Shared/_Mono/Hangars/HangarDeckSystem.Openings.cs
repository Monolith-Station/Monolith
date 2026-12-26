using System.Numerics;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using PhysicsTransform = Robust.Shared.Physics.Transform;

namespace Content.Shared._Mono.Hangars;

[ByRefEvent]
public record struct HangarImpactEvent(Fixture Hangar, Fixture Ship, Vector2 Point, Vector2 Normal,
    Vector2 HangarVelocity, Vector2 ShipVelocity, Vector2 HangarPoint, Vector2 ShipPoint);

public abstract partial class HangarDeckSystem
{
    private List<HangarImpactEvent> _impacts = new();
    private List<(EntityUid Grid, HangarContactCacheComponent Deck, Fixture Our, Fixture Other)> _checkContacts = new();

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

    private float _stepTime;

    private bool SkipGridContact(EntityUid uid, HangarContactCacheComponent deck, Fixture fixture, Fixture other, bool resolve)
    {
        if (!deck.Split.TryGetValue(fixture, out var runs) || other.Shape is not PolygonShape { VertexCount: 4 } shape)
            return false;

        List<Box2>? otherRuns = null;
        if (TryComp<HangarContactCacheComponent>(other.Owner, out var otherDeck))
        {
            if (otherDeck.PassableFixtures.Contains(other))
                return true;
            otherDeck.Split.TryGetValue(other, out otherRuns);
        }

        var host = _physics.GetPhysicsTransform(uid);
        var relative = PhysicsTransform.InvMulTransforms(host, _physics.GetPhysicsTransform(other.Owner));
        var axis = new Vector2(relative.Quaternion2D.C, relative.Quaternion2D.S);
        var normal = new Vector2(-axis.Y, axis.X);
        var bounds = shape.ComputeAABB(PhysicsTransform.Empty, 0).Enlarged(-shape.Radius);
        for (var i = 0; i < (otherRuns?.Count ?? 1); i++)
        {
            var box = otherRuns == null ? bounds : otherRuns[i];
            var center = PhysicsTransform.Mul(relative, box.Center);
            var half = box.Size * 0.5f;
            var projected = Vector2.Abs(axis) * half.X + Vector2.Abs(normal) * half.Y;
            foreach (var run in runs)
            {
                var offset = center - run.Center;
                var extent = run.Size * 0.5f;
                var overlap = projected + extent - Vector2.Abs(offset);
                if (overlap.X <= PhysicsConstants.LinearSlop || overlap.Y <= PhysicsConstants.LinearSlop)
                    continue;

                var along = half.X + Vector2.Dot(extent, Vector2.Abs(axis)) - MathF.Abs(Vector2.Dot(offset, axis));
                var across = half.Y + Vector2.Dot(extent, Vector2.Abs(normal)) - MathF.Abs(Vector2.Dot(offset, normal));
                var depth = MathF.Min(MathF.Min(along, across), MathF.Min(overlap.X, overlap.Y));
                if (depth <= PhysicsConstants.LinearSlop)
                    continue;

                var exit = overlap.X < overlap.Y ? Vector2.UnitX : Vector2.UnitY;
                if (MathF.Min(along, across) < MathF.Min(overlap.X, overlap.Y))
                    exit = along < across ? axis : normal;
                if (Vector2.Dot(offset, exit) < 0)
                    exit = -exit;

                var outer = fixture.Shape.ComputeAABB(PhysicsTransform.Empty, 0).Enlarged(-fixture.Shape.Radius);
                var shipExit = PhysicsTransform.MulT(relative.Quaternion2D, exit);
                var extra = Vector2.Dot(outer.Center - run.Center, exit) +
                            Vector2.Dot((outer.Size - run.Size) * 0.5f, Vector2.Abs(exit)) +
                            Vector2.Dot(box.Center - bounds.Center, shipExit) +
                            Vector2.Dot((bounds.Size - box.Size) * 0.5f, Vector2.Abs(shipExit));
                var point = ContactPoint(run, center, half, axis, normal, exit, shipExit);
                var shipPoint = PhysicsTransform.MulT(relative, point);
                var worldNormal = PhysicsTransform.Mul(host.Quaternion2D, exit);
                var shipVelocity = _physics.GetLinearVelocity(other.Owner, shipPoint);
                var hangarVelocity = _physics.GetLinearVelocity(uid, point);
                var closing = -Vector2.Dot(shipVelocity - hangarVelocity, worldNormal);
                if (closing < 0)
                    continue;
                if (extra <= PhysicsConstants.LinearSlop)
                    return false;
                if (!resolve)
                    continue;

                if (closing > 0)
                {
                    var hangarPoint = run.Enlarged(-PhysicsConstants.PolygonRadius).ClosestPoint(point);
                    var hullPoint = box.Enlarged(-PhysicsConstants.PolygonRadius).ClosestPoint(shipPoint);
                    _impacts.Add(new(fixture, other, PhysicsTransform.Mul(host, point), worldNormal,
                        hangarVelocity, shipVelocity, hangarPoint, hullPoint));
                }
                StopAtHull(uid, other.Owner, point, shipPoint, worldNormal, closing);
            }
        }
        return true;
    }

    private void AfterSolve(ref PhysicsUpdateAfterSolveEvent args)
    {
        for (var i = 0; i < _impacts.Count; i++)
        {
            var impact = _impacts[i];
            RaiseLocalEvent(ref impact);
        }
        _impacts.Clear();
    }

    private static Vector2 ContactPoint(Box2 run, Vector2 center, Vector2 half, Vector2 axis, Vector2 normal,
        Vector2 exit, Vector2 shipExit)
    {
        if (MathF.Min(MathF.Abs(axis.X), MathF.Abs(axis.Y)) <= PhysicsConstants.LinearSlop)
        {
            var extent = Vector2.Abs(axis) * half.X + Vector2.Abs(normal) * half.Y;
            return (Vector2.Max(run.BottomLeft, center - extent) + Vector2.Min(run.TopRight, center + extent)) * 0.5f;
        }

        if (exit.X == 0 || exit.Y == 0)
            return run.ClosestPoint(center - axis * MathF.CopySign(half.X, shipExit.X) - normal * MathF.CopySign(half.Y, shipExit.Y));

        return new Vector2(exit.X > 0 ? run.Right : run.Left, exit.Y > 0 ? run.Top : run.Bottom);
    }

    private void StopAtHull(EntityUid hangar, EntityUid ship, Vector2 point, Vector2 shipPoint,
        Vector2 normal, float closing)
    {
        var a = Comp<PhysicsComponent>(hangar);
        var b = Comp<PhysicsComponent>(ship);
        var armA = _transform.GetWorldRotation(hangar).RotateVec(point - a.LocalCenter);
        var armB = _transform.GetWorldRotation(ship).RotateVec(shipPoint - b.LocalCenter);
        var torqueA = Vector2Helpers.Cross(armA, normal);
        var torqueB = Vector2Helpers.Cross(armB, normal);
        var invIA = a.InvMass > 0f ? a.InvI : 0f;
        var invIB = b.InvMass > 0f ? b.InvI : 0f;
        var inverse = a.InvMass + b.InvMass + torqueA * torqueA * invIA + torqueB * torqueB * invIB;
        if (inverse <= 0)
            return;

        var acceleration = Vector2.Dot(a.Force * a.InvMass - b.Force * b.InvMass, normal) +
                           torqueA * a.Torque * invIA - torqueB * b.Torque * invIB;
        var speed = closing + acceleration * _stepTime;
        if (speed <= 0)
            return;

        var impulse = normal * (speed / inverse);
        if (a.InvMass > 0)
            _physics.ApplyLinearImpulse(hangar, -impulse, point, body: a);
        if (b.InvMass > 0)
            _physics.ApplyLinearImpulse(ship, impulse, shipPoint, body: b);
    }
}
