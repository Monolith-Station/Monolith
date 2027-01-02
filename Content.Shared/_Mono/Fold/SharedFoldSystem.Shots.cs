using System.Numerics;
using Content.Shared._Mono.Weapons;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;

namespace Content.Shared._Mono.Fold;

public abstract partial class SharedFoldSystem
{
    private void InitializeShots()
    {
        SubscribeLocalEvent<FoldSurfaceComponent, RayRedirectEvent>(OnRay);
        SubscribeLocalEvent<FoldSurfaceComponent, ProjectileRedirectEvent>(OnProjectile);
        SubscribeLocalEvent<FoldSurfaceComponent, PredictProjectileRedirectEvent>(OnPredictProjectile);
    }

    private void OnRay(Entity<FoldSurfaceComponent> wall, ref RayRedirectEvent args)
    {
        if (args.Redirect != null || !TryLink(wall, args.Origin, args.Direction, out var entry, out var exit, out var point, out _))
            return;

        args.Redirect = new RayRedirect(new MapCoordinates(point + exit.Normal * 0.025f, args.Origin.MapId),
            entry.TurnTo(exit).RotateVec(args.Direction));
    }

    private void OnProjectile(Entity<FoldSurfaceComponent> wall, ref ProjectileRedirectEvent args)
    {
        var bullet = args.Projectile;
        if (args.Redirected || !TryComp<FixturesComponent>(bullet.Owner, out var fixtures) ||
            !fixtures.Fixtures.TryGetValue(SharedProjectileSystem.ProjectileFixture, out var fixture) ||
            !TryBulletPath(wall, Xforms.GetMapCoordinates(bullet.Owner), _physics.GetMapLinearVelocity(bullet.Owner, bullet.Comp2),
                Xforms.GetWorldRotation(bullet.Owner), fixture, out var path))
            return;

        Transfer(bullet.Owner, wall, path.Wall, path.Exit.Position, path.Turn);
        bullet.Comp1.IgnoreShooter = false;
        args.Redirected = true;
    }

    private void OnPredictProjectile(Entity<FoldSurfaceComponent> wall, ref PredictProjectileRedirectEvent args)
    {
        if (args.Redirect != null || !TryBulletPath(wall, Xforms.ToMapCoordinates(args.Origin),
                args.Velocity + _physics.GetMapLinearVelocity(args.Origin), args.Rotation, args.Fixture, out var path))
            return;

        var exit = Xforms.ToCoordinates(Transform(path.Wall).ParentUid, path.Exit);
        args.Redirect = new ProjectileContinuation(exit, path.Velocity - _physics.GetMapLinearVelocity(exit), path.Turn, path.Time);
    }

    private readonly record struct BulletPath(EntityUid Wall, MapCoordinates Exit, Angle Turn, Vector2 Velocity, float Time);

    private bool TryBulletPath(Entity<FoldSurfaceComponent> wall, MapCoordinates start, Vector2 velocity, Angle rotation,
        Fixture fixture, out BulletPath path)
    {
        path = default;
        velocity -= _physics.GetMapLinearVelocity(wall.Owner);
        if (!TryLink(wall, start, velocity, out var entry, out var exit, out var point, out var destination))
            return false;

        var bounds = fixture.Shape.ComputeAABB(new Robust.Shared.Physics.Transform(Vector2.Zero, rotation), 0);
        var extent = Vector2.Dot(bounds.Size * 0.5f, Vector2.Abs(entry.Normal));
        var center = Vector2.Dot(bounds.Center, entry.Normal);
        var distance = Vector2.Dot(start.Position - entry.Center.Position, entry.Normal) + center - extent;
        var time = MathF.Max(0f, distance / -Vector2.Dot(velocity, entry.Normal));
        var turn = entry.TurnTo(exit);
        var position = point + exit.Normal * (extent + center + 0.035f);
        var motion = turn.RotateVec(velocity) + _physics.GetMapLinearVelocity(destination);
        path = new BulletPath(destination, new MapCoordinates(position, start.MapId), turn, motion, time);
        return true;
    }

    private bool TryLink(Entity<FoldSurfaceComponent> wall, MapCoordinates start, Vector2 direction,
        out Mouth entry, out Mouth exit, out Vector2 point, out EntityUid destination)
    {
        destination = default;
        entry = exit = default;
        point = default;
        var surface = wall.Comp;
        var face = new Face(wall.Owner, surface.Projector, surface.Sequence, surface.Second, surface.Color, surface.Normal);
        if (!IsMounted(face))
            return false;

        entry = GetMouth(face);
        var approach = -Vector2.Dot(direction, entry.Normal);
        var delta = start.Position - entry.Center.Position;
        var distance = Vector2.Dot(delta, entry.Normal);
        if (approach <= 0.0001f || distance < -0.02f || entry.Center.MapId != start.MapId)
            return false;

        var side = Vector2.Dot(delta + direction * (distance / approach), entry.Tangent);
        if (MathF.Abs(side) > 0.49f)
            return false;

        Collect();
        if (!Partner(face, out var other))
            return false;

        destination = other.Wall;
        exit = GetMouth(other);
        point = exit.Center.Position - exit.Tangent * side;
        return true;
    }
}
