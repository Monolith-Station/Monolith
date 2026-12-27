using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._Mono.Weapons.Ranged.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Projectiles;
using Robust.Server.Physics;
using Robust.Shared.Physics.Systems;

namespace Content.Server.Projectiles;

public sealed partial class ProjectileSystem
{
    [Dependency] private ProjectileGridPhaseSystem _phase = default!;
    [Dependency] private EntityQuery<ProjectileGridPhaseComponent> _phaseQuery;
    [Dependency] private EntityQuery<RequireProjectileTargetComponent> _targetQuery;
    [Dependency] private RequireProjectileTargetSystem _targeting = default!;

    private ProjectileSweep _sweep = default!;

    private void BeforeSolve(ref PhysicsUpdateBeforeSolveEvent ev) => _sweep.BeforeSolve(ev.DeltaTime);
    private void AfterSolve(ref PhysicsUpdateAfterSolveEvent ev) => _sweep.AfterSolve(ev.DeltaTime);

    private sealed class ProjectileSweep(ProjectileSystem system, IEntityManager entities)
        : SweptCollision<ProjectileComponent>(entities, ProjectileFixture)
    {
        protected override bool TryStart(Entity<ProjectileComponent> body, out Vector2 launchOffset)
        {
            launchOffset = body.Comp.LaunchOffset;
            if (body.Comp.ProjectileSpent || body.Comp is { OnlyCollideWhenShot: true, Weapon: null })
                return false;

            body.Comp.LaunchOffset = Vector2.Zero;
            return true;
        }

        protected override bool IsActive(Entity<ProjectileComponent> body) => !body.Comp.ProjectileSpent;

        protected override bool ShouldSweep(float distance, float stepTime, Box2 bounds)
            => system.ShouldRaycastProjectile(distance, stepTime, bounds);

        protected override bool CanHit(Entity<ProjectileComponent> body, EntityUid other)
        {
            if (body.Comp.IgnoreShooter && (other == body.Comp.Shooter || other == body.Comp.Weapon))
                return false;

            return !system._phaseQuery.TryComp(body.Owner, out var phase) || !system._phase.ShouldPhase(phase, other);
        }

        protected override bool ShouldPassThrough(Entity<ProjectileComponent> body, EntityUid other)
            => system._targetQuery.TryComp(other, out var required) &&
               system._targeting.ShouldPassThrough((other, required), body);
    }
}
