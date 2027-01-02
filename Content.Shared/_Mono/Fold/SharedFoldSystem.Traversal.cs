using System.Numerics;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._Mono.Fold;

public abstract partial class SharedFoldSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedBroadphaseSystem _broadphase = default!;
    [Dependency] private SharedJointSystem _joints = default!;

    private readonly HashSet<EntityUid> _nearby = new();
    private readonly HashSet<EntityUid> _blocked = new();
    private readonly List<DistanceJoint> _paused = new();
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
        SolvePulls(args.Prediction, args.DeltaTime);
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

                if (!HasComp<ThrownItemComponent>(uid) && !HasComp<FoldPullComponent>(uid) &&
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
        foreach (var joint in _paused)
            _joints.SetEnabled(joint, true);
        _paused.Clear();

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

            var destination = exit.Center.Position + exit.Normal * Math.Clamp(depth, 0.01f, pass.Radius) - exit.Tangent * side;
            if (MathF.Abs(side) + pass.Radius > 0.51f || !Clear(uid, pass.Exit.Wall, exit, side, pass.Radius))
            {
                Xforms.SetWorldPosition(uid, entry.Center.Position + entry.Normal * (pass.Radius + 0.02f) + entry.Tangent * side);
                continue;
            }

            Transfer(uid, pass.Entry.Wall, pass.Exit.Wall, destination, entry.TurnTo(exit));
            if (TryComp<PullerComponent>(uid, out var puller) && puller.Pulling is { } target)
                CrossPull(target, pass.Entry, pass.Exit);
            if (TryComp<PullableComponent>(uid, out var pulled) && pulled.BeingPulled)
                CrossPull(uid, pass.Exit, pass.Entry);
        }
    }

    private void CrossPull(EntityUid target, Face near, Face far)
    {
        if (TryComp<FoldPullComponent>(target, out var split))
        {
            if (split.Near != far.Wall || split.Far != near.Wall ||
                split.NearSequence != far.Sequence || split.FarSequence != near.Sequence || split.Gun != near.Gun)
                BreakPull(target);
            else
                RemComp<FoldPullComponent>(target);
            return;
        }

        split = AddComp<FoldPullComponent>(target);
        split.Near = near.Wall;
        split.Far = far.Wall;
        split.Gun = near.Gun;
        split.NearSequence = near.Sequence;
        split.FarSequence = far.Sequence;
        Dirty(target, split);
    }

    private void ReleasePulls(EntityUid wall)
    {
        if (Timing.ApplyingState)
            return;

        var query = AllEntityQuery<FoldPullComponent>();
        while (query.MoveNext(out var target, out var split))
        {
            if (split.Near == wall || split.Far == wall)
                BreakPull(target);
        }
    }

    private void BreakPull(EntityUid target)
    {
        if (TryComp<PullableComponent>(target, out var pulled) && pulled.PullJointId is { } id)
            _joints.RemoveJoint(target, id);
        RemComp<FoldPullComponent>(target);
    }

    private void SolvePulls(bool prediction, float dt)
    {
        var query = EntityQueryEnumerator<FoldPullComponent, PullableComponent, JointComponent, PhysicsComponent>();
        while (query.MoveNext(out var uid, out var split, out var pulled, out var joints, out var body))
        {
            if (pulled.Puller is not { } owner || pulled.PullJointId is not { } id ||
                !joints.GetJoints.TryGetValue(id, out var joint) || joint is not DistanceJoint { Enabled: true } rope)
                continue;

            // Only bypass the straight-line constraint for this physics step.
            _joints.SetEnabled(rope, false);
            _paused.Add(rope);
            if (!TryComp<PhysicsComponent>(owner, out var other) || prediction && !body.Predict && !other.Predict)
                continue;

            if (!TryMouth(split.Near, split.NearSequence, split.Gun, out var near) ||
                !TryMouth(split.Far, split.FarSequence, split.Gun, out var far) ||
                near.Center.MapId != far.Center.MapId || Transform(uid).MapID != near.Center.MapId ||
                Transform(owner).MapID != far.Center.MapId)
            {
                if (!prediction)
                    BreakPull(uid);
                continue;
            }

            var a = Xforms.GetWorldPosition(uid) - near.Center.Position;
            var b = Xforms.GetWorldPosition(owner) - far.Center.Position;
            var da = MathF.Max(0f, Vector2.Dot(a, near.Normal));
            var db = MathF.Max(0f, Vector2.Dot(b, far.Normal));
            var side = (Vector2.Dot(a, near.Tangent) * db - Vector2.Dot(b, far.Tangent) * da) / MathF.Max(0.001f, da + db);
            var limit = MathF.Max(0f, 0.49f - PassageRadius(uid, body));
            side = Math.Clamp(side, -limit, limit);
            a -= near.Tangent * side;
            b += far.Tangent * side;
            var lengthA = a.Length();
            var lengthB = b.Length();
            var stretch = lengthA + lengthB - rope.MaxLength;
            if (stretch > 1.5f)
            {
                if (!prediction)
                    BreakPull(uid);
                continue;
            }

            var invMass = body.InvMass + other.InvMass;
            if (invMass <= 0f || dt <= 0f)
                continue;

            a /= MathF.Max(0.001f, lengthA);
            b /= MathF.Max(0.001f, lengthB);
            var va = _physics.GetMapLinearVelocity(uid, body) - _physics.GetMapLinearVelocity(split.Near);
            var vb = _physics.GetMapLinearVelocity(owner, other) - _physics.GetMapLinearVelocity(split.Far);
            var speed = Vector2.Dot(va, a) + Vector2.Dot(vb, b);
            var correction = stretch > 0f ? stretch * 0.3f : stretch;
            var tension = (speed + correction / dt) / invMass;
            if (tension <= 0f)
                continue;

            if (!prediction || body.Predict)
                _physics.ApplyLinearImpulse(uid, -a * tension, body: body);
            if (!prediction || other.Predict)
                _physics.ApplyLinearImpulse(owner, -b * tension, body: other);
        }
    }

    private bool TryMouth(EntityUid wall, uint sequence, NetEntity gun, out Mouth mouth)
    {
        foreach (var face in Faces)
        {
            if (face.Wall == wall && face.Sequence == sequence && face.Gun == gun)
            {
                mouth = GetMouth(face);
                return true;
            }
        }

        mouth = default;
        return false;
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
        var controller = Comp<PhysicsComponent>(uid).BodyType == BodyType.KinematicController;
        foreach (var blocker in _blocked)
        {
            if (blocker == uid || blocker == wall || HasComp<MapGridComponent>(blocker))
                continue;
            if (controller && TryComp<PhysicsComponent>(blocker, out var body) && body.BodyType == BodyType.KinematicController)
                continue;
            if (TryComp<PullableComponent>(uid, out var pulled) && pulled.Puller == blocker ||
                TryComp<PullerComponent>(uid, out var puller) && puller.Pulling == blocker)
                continue;
            if (_physics.IsCurrentlyHardCollidable(uid, blocker))
                return false;
        }
        return true;
    }
}
