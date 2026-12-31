using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._Mono.Weapons.Ranged.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Projectiles;
using Robust.Server.Physics;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server.Projectiles;

public sealed partial class ProjectileSystem
{
    [Dependency] private ProjectileGridPhaseSystem _phase = default!;
    [Dependency] private EntityQuery<ProjectileGridPhaseComponent> _phaseQuery;
    [Dependency] private EntityQuery<RequireProjectileTargetComponent> _targetQuery;
    [Dependency] private RequireProjectileTargetSystem _targeting = default!;

    private ProjectileSweep _sweep = default!;

    private ZSegmentSweep? _zSweep;
    private Dictionary<EntityUid, CEZShotComponent> _crossings = new();
    private bool _hasZLaunch;
    private readonly Dictionary<EntityUid, Vector2> _redirected = new();

    private void BeforeSolve(ref PhysicsUpdateBeforeSolveEvent ev)
    {
        if (_hasZLaunch && ev.DeltaTime > 0f)
        {
            _hasZLaunch = false;
            PrepareZCrossings(launch: true);
            FinishZCrossings(ev.DeltaTime, launch: true);
        }

        _sweep.BeforeSolve(ev.DeltaTime);
        var query = EntityQueryEnumerator<CEZShotComponent, TransformComponent>();
        while (query.MoveNext(out _, out var state, out var xform))
            state.Start = _zTransform.GetWorldPosition(xform);
    }

    private void AfterSolve(ref PhysicsUpdateAfterSolveEvent ev)
    {
        if (ev.DeltaTime > 0f)
            PrepareZCrossings(launch: false);
        _sweep.AfterSolve(ev.DeltaTime);
        FinishZCrossings(ev.DeltaTime, launch: false);

        foreach (var (uid, origin) in _redirected)
        {
            if (!TryComp<ProjectileComponent>(uid, out var projectile) || projectile.ProjectileSpent)
                continue;
            projectile.LaunchOffset = _zTransform.GetWorldPosition(uid) - origin;
            _zTransform.SetWorldPosition(uid, origin);
        }
        _redirected.Clear();
    }

    private void PrepareZCrossings(bool launch)
    {
        var query = EntityQueryEnumerator<CEZShotComponent, TransformComponent, PhysicsComponent>();
        while (query.MoveNext(out var uid, out var state, out var xform, out var body))
        {
            var shot = state.Shot;
            var projectile = state.Projectile;
            if (projectile == null || projectile.Deleted || projectile.ProjectileSpent || xform.MapUid != shot.Source ||
                !body.CanCollide || !body.Awake || EntityManager.IsQueuedForDeletion(uid))
            {
                RemComp<CEZShotComponent>(uid);
                continue;
            }

            if (launch ? projectile.LaunchOffset == Vector2.Zero : state.Start == null)
                continue;

            var position = _zTransform.GetWorldPosition(xform);
            var start = launch ? position : state.Start.GetValueOrDefault();
            var step = launch ? projectile.LaunchOffset : position - start;
            state.Start = null;
            var advance = Vector2.Dot(step, shot.Direction);
            var toOpening = Vector2.Dot(shot.Aim - start, shot.Direction);
            if (advance <= 0f || toOpening < -PhysicsConstants.LinearSlop)
            {
                RemComp<CEZShotComponent>(uid);
                continue;
            }

            if (toOpening > advance)
                continue;

            var fraction = Math.Clamp(toOpening / advance, 0f, 1f);
            var crossing = start + step * fraction;
            if (!TryGetZShotDestination(shot, crossing, out state.Destination) ||
                !TryComp<FixturesComponent>(uid, out var fixtures) || !fixtures.Fixtures.ContainsKey(ProjectileFixture))
            {
                RemComp<CEZShotComponent>(uid);
                continue;
            }

            state.SourceClear = false;
            state.Remainder = step * (1f - fraction);
            if (launch)
            {
                state.SweepOffset = step * fraction;
                projectile.LaunchOffset = Vector2.Zero;
            }
            else
            {
                _zTransform.SetWorldPosition((uid, xform), crossing);
            }
            _crossings.Add(uid, state);
        }
    }

    private void FinishZCrossings(float stepTime, bool launch)
    {
        if (_crossings.Count == 0)
            return;

        _zSweep ??= new ZSegmentSweep(this, EntityManager);
        if (launch)
            _zSweep.BeforeSolve(stepTime);

        var sweepRemainder = false;
        foreach (var (uid, state) in _crossings)
        {
            if (!state.SourceClear || state.Deleted || state.Projectile.Deleted || state.Projectile.ProjectileSpent ||
                EntityManager.IsQueuedForDeletion(uid) || !TryComp(uid, out TransformComponent? xform) ||
                xform.MapUid != state.Shot.Source || !AtOrigin(xform, state.Destination.Position) ||
                !TryComp(uid, out PhysicsComponent? body))
                continue;

            CrossZShot(uid, xform, body, state.Destination);
            if (launch)
                state.Projectile.LaunchOffset = state.Remainder;
            else
            {
                state.SweepOffset = state.Remainder;
                sweepRemainder |= state.SweepOffset != Vector2.Zero;
            }
        }

        if (sweepRemainder)
            _zSweep.BeforeSolve(stepTime);

        foreach (var (uid, state) in _crossings)
        {
            if (state.Deleted)
                continue;

            if (!state.SourceClear && !state.Projectile.ProjectileSpent &&
                TryComp(uid, out TransformComponent? xform) && xform.MapUid == state.Shot.Source)
                continue;

            RemComp<CEZShotComponent>(uid);
        }
        _crossings.Clear();
    }

    private bool CanSweepHit(Entity<ProjectileComponent> body, EntityUid other)
    {
        if (body.Comp.IgnoreShooter && (other == body.Comp.Shooter || other == body.Comp.Weapon))
            return false;

        return !_phaseQuery.TryComp(body.Owner, out var phase) || !_phase.ShouldPhase(phase, other);
    }

    private bool SweepPassesThrough(Entity<ProjectileComponent> body, EntityUid other, CEZShotComponent? crossing)
    {
        if (_targetQuery.TryComp(other, out var required) && _targeting.ShouldPassThrough((other, required), body))
            return true;

        if (crossing != null)
            crossing.SourceClear = false;
        return false;
    }

    private sealed class ZSegmentSweep(ProjectileSystem system, IEntityManager entities)
        : SweptCollision<CEZShotComponent>(entities, ProjectileFixture)
    {
        protected override bool TryStart(Entity<CEZShotComponent> body, out Vector2 launchOffset)
        {
            launchOffset = body.Comp.SweepOffset;
            body.Comp.SweepOffset = Vector2.Zero;
            if (launchOffset == Vector2.Zero)
                return false;

            body.Comp.SourceClear = true;
            return true;
        }

        protected override bool IsActive(Entity<CEZShotComponent> body) => false;
        protected override bool ShouldSweep(float distance, float stepTime, Box2 bounds) => false;

        protected override bool CanHit(Entity<CEZShotComponent> body, EntityUid other)
            => system.CanSweepHit((body.Owner, body.Comp.Projectile), other);

        protected override bool ShouldPassThrough(Entity<CEZShotComponent> body, EntityUid other)
            => system.SweepPassesThrough((body.Owner, body.Comp.Projectile), other, body.Comp);
    }

    private sealed class ProjectileSweep(ProjectileSystem system, IEntityManager entities)
        : SweptCollision<ProjectileComponent>(entities, ProjectileFixture)
    {
        protected override bool TryStart(Entity<ProjectileComponent> body, out Vector2 launchOffset)
        {
            _crossing = null;
            launchOffset = body.Comp.LaunchOffset;
            if (body.Comp.ProjectileSpent || body.Comp is { OnlyCollideWhenShot: true, Weapon: null })
                return false;

            body.Comp.LaunchOffset = Vector2.Zero;
            return true;
        }

        private CEZShotComponent? _crossing;

        protected override bool IsActive(Entity<ProjectileComponent> body)
        {
            _crossing = null;
            if (body.Comp.ProjectileSpent || system._redirected.ContainsKey(body.Owner))
                return false;

            if (system._crossings.Count > 0 && system._crossings.TryGetValue(body.Owner, out _crossing))
                _crossing.SourceClear = true;
            return true;
        }

        protected override bool ShouldSweep(float distance, float stepTime, Box2 bounds)
            => _crossing != null || system.ShouldRaycastProjectile(distance, stepTime, bounds);

        protected override bool CanHit(Entity<ProjectileComponent> body, EntityUid other)
            => system.CanSweepHit(body, other);

        protected override bool ShouldPassThrough(Entity<ProjectileComponent> body, EntityUid other)
            => system.SweepPassesThrough(body, other, _crossing);
    }
}
