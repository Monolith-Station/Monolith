// Mono Start - Cross-Z projectile routing, eris-webserv/Monolith pzn_planet_redo
using System.Numerics;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server.Projectiles;

public sealed partial class ProjectileSystem
{
    [Dependency] private SharedTransformSystem _zTransform = default!;
    [Dependency] private SharedPhysicsSystem _zPhysics = default!;

    internal void ArmZShot(Entity<ProjectileComponent> projectile, ZShot shot)
    {
        if (!TryComp(projectile, out TransformComponent? xform) || xform.MapUid != shot.Source ||
            !AtOrigin(xform, shot.Origin))
            return;

        var state = EnsureComp<CEZShotComponent>(projectile);
        state.Shot = shot;
        state.Projectile = projectile.Comp;
        _hasZLaunch |= projectile.Comp.LaunchOffset != Vector2.Zero;
    }

    private void CrossZShot(EntityUid uid, TransformComponent xform, PhysicsComponent body, MapCoordinates destination)
    {
        var velocity = _zPhysics.GetMapLinearVelocity(uid, body, xform);
        var rotation = _zTransform.GetWorldRotation(xform);
        _zTransform.SetMapCoordinates((uid, xform), destination);
        _zTransform.SetWorldRotation(xform, rotation);
        var parentVelocity = _zPhysics.GetMapLinearVelocity(uid, body, xform) - body.LinearVelocity;
        _zPhysics.SetLinearVelocity(uid, velocity - parentVelocity, body: body);
    }
}

[UnsavedComponent, RegisterComponent]
public sealed partial class CEZShotComponent : Component
{
    internal SharedProjectileSystem.ZShot Shot;
    internal ProjectileComponent Projectile = default!;
    internal Vector2? Start;
    internal Vector2 SweepOffset;
    internal Vector2 Remainder;
    internal MapCoordinates Destination;
    internal bool SourceClear;
}
// Mono End
