using System.Numerics;
using Content.Shared.Movement.Components;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._Mono.Fold;

public abstract partial class SharedFoldSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedBroadphaseSystem _broadphase = default!;

    private readonly HashSet<EntityUid> _nearby = new();
    private readonly HashSet<EntityUid> _blocked = new();
    private Dictionary<EntityUid, Passage> _passing = new();
    private Dictionary<EntityUid, Passage> _nextPass = new();

    private readonly record struct Passage(Face Entry, Face Exit, float Radius);

    private void OnContact(Entity<FoldSurfaceComponent> wall, ref PreventCollideEvent args)
    {
        if (_passing.TryGetValue(args.OtherEntity, out var pass) && pass.Entry.Wall == wall.Owner)
            args.Cancelled = true;
    }

    protected HashSet<EntityUid> Nearby(Mouth entry)
    {
        _nearby.Clear();
        _lookup.GetEntitiesInRange(entry.Center.MapId, entry.Center.Position, 1.5f, _nearby, LookupFlags.Dynamic | LookupFlags.Sensors);
        return _nearby;
    }

    private void BeforeSolve(ref PhysicsUpdateBeforeSolveEvent args)
    {
        Collect();
        _nextPass.Clear();
        foreach (var face in Faces)
        {
            if (!Partner(face, out var other))
                continue;

            var entry = GetMouth(face);
            var exit = GetMouth(other);
            foreach (var uid in Nearby(entry))
            {
                if (!TryComp<PhysicsComponent>(uid, out var body) || args.Prediction && !body.Predict ||
                    !body.CanCollide || HasComp<MapGridComponent>(uid) || Transform(uid).Anchored)
                    continue;

                if (!HasComp<ThrownItemComponent>(uid) &&
                    (!body.Hard || HasComp<ProjectileComponent>(uid) ||
                     body.BodyType != BodyType.Dynamic && !_physics.IsCurrentlyHardCollidable(uid, face.Wall)))
                    continue;

                var delta = Xforms.GetWorldPosition(uid) - entry.Center.Position;
                var distance = Vector2.Dot(delta, entry.Normal);
                if (distance < -0.01f || distance > 1.5f)
                    continue;

                var radius = PassageRadius(uid, body);
                if (radius < 0.01f || radius > 0.51f)
                    continue;
                var side = Vector2.Dot(delta, entry.Tangent);
                if (MathF.Abs(side) + radius > 0.51f)
                    continue;

                var velocity = _physics.GetMapLinearVelocity(uid, body) - _physics.GetMapLinearVelocity(face.Wall);
                var approach = -Vector2.Dot(velocity, entry.Normal);
                if (distance > radius + 0.1f + MathF.Max(0f, approach * args.DeltaTime))
                    continue;

                if (approach > 0 && !Clear(uid, other.Wall, exit, side, radius))
                    continue;

                _nextPass.TryAdd(uid, new Passage(face, other, radius));
            }
        }

        (_passing, _nextPass) = (_nextPass, _passing);
        foreach (var (uid, pass) in _passing)
        {
            if (!_nextPass.TryGetValue(uid, out var old) || old.Entry.Wall != pass.Entry.Wall)
                Refilter(uid);
        }
        foreach (var uid in _nextPass.Keys)
        {
            if (!_passing.ContainsKey(uid))
                Refilter(uid);
        }
    }

    private float PassageRadius(EntityUid uid, PhysicsComponent body)
    {
        if (!TryComp<FixturesComponent>(uid, out var fixtures))
            return 0f;

        // A spinning item should not change size halfway through the opening.
        var bounds = Box2.Empty;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (body.Hard && !fixture.Hard)
                continue;
            for (var i = 0; i < fixture.Shape.ChildCount; i++)
                bounds = bounds.Union(fixture.Shape.ComputeAABB(Robust.Shared.Physics.Transform.Empty, i));
        }

        return MathF.Max(bounds.Width, bounds.Height) * 0.5f;
    }

    private void Refilter(EntityUid uid)
    {
        if (!TryComp<FixturesComponent>(uid, out var fixtures))
            return;
        foreach (var fixture in fixtures.Fixtures.Values)
            _broadphase.Refilter(uid, fixture);
    }

    private void AfterSolve(ref PhysicsUpdateAfterSolveEvent args)
    {
        foreach (var (uid, pass) in _passing)
        {
            if (TerminatingOrDeleted(uid) || !IsMounted(pass.Entry) || !IsMounted(pass.Exit))
                continue;

            var entry = GetMouth(pass.Entry);
            var exit = GetMouth(pass.Exit);
            var delta = Xforms.GetWorldPosition(uid) - entry.Center.Position;
            var depth = -Vector2.Dot(delta, entry.Normal);
            if (depth < 0f)
                continue;

            var side = Vector2.Dot(delta, entry.Tangent);
            var velocity = _physics.GetMapLinearVelocity(uid) - _physics.GetMapLinearVelocity(pass.Entry.Wall);
            if (Vector2.Dot(velocity, entry.Normal) >= 0f)
                continue;

            if (MathF.Abs(side) + pass.Radius > 0.51f || !Clear(uid, pass.Exit.Wall, exit, side, pass.Radius))
            {
                Xforms.SetWorldPosition(uid, entry.Center.Position + entry.Normal * (pass.Radius + 0.02f) + entry.Tangent * side);
                continue;
            }

            var destination = exit.Center.Position + exit.Normal * Math.Clamp(depth, 0.01f, pass.Radius) - exit.Tangent * side;
            Transfer(uid, pass.Entry.Wall, pass.Exit.Wall, destination, entry.TurnTo(exit));
        }
    }

    private void Transfer(EntityUid uid, EntityUid entry, EntityUid exit, Vector2 destination, Angle turn)
    {
        var velocity = _physics.GetMapLinearVelocity(uid) - _physics.GetMapLinearVelocity(entry);
        Xforms.SetWorldPositionRotation(uid, destination, Xforms.GetWorldRotation(uid) + turn);
        var relative = turn.RotateVec(velocity) + _physics.GetMapLinearVelocity(exit)
            - _physics.GetMapLinearVelocity(Transform(uid).Coordinates);
        _physics.SetLinearVelocity(uid, relative);
        if (TryComp<InputMoverComponent>(uid, out var mover))
        {
            var parent = Transform(uid).ParentUid;
            var oldRotation = TryComp(mover.RelativeEntity, out TransformComponent? old)
                ? Xforms.GetWorldRotation(old)
                : Angle.Zero;
            var delta = turn + oldRotation - Xforms.GetWorldRotation(parent);
            mover.RelativeEntity = parent;
            mover.RelativeRotation += delta;
            mover.TargetRelativeRotation += delta;
            Dirty(uid, mover);
        }

        OnTransferred(uid);
    }

    protected virtual void OnTransferred(EntityUid uid) { }

    private bool Clear(EntityUid uid, EntityUid wall, Mouth exit, float side, float radius)
    {
        var center = exit.Center.Position + exit.Normal * radius - exit.Tangent * side;
        var clearance = Box2.CenteredAround(center, new Vector2(radius * 1.95f));
        _blocked.Clear();
        _lookup.GetEntitiesIntersecting(exit.Center.MapId, clearance, _blocked, LookupFlags.Static | LookupFlags.Dynamic);
        foreach (var blocker in _blocked)
        {
            if (blocker != uid && blocker != wall && !HasComp<MapGridComponent>(blocker) &&
                _physics.IsCurrentlyHardCollidable(uid, blocker))
                return false;
        }
        return true;
    }
}
