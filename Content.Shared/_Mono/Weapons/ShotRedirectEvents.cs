using System.Numerics;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;

namespace Content.Shared._Mono.Weapons;

[ByRefEvent]
public record struct RayRedirectEvent(MapCoordinates Origin, Vector2 Direction)
{
    public const int MaxRedirects = 8;
    public RayRedirect? Redirect;
}

public readonly record struct RayRedirect(MapCoordinates Origin, Vector2 Direction);

[ByRefEvent]
public record struct ProjectileRedirectEvent(Entity<ProjectileComponent, PhysicsComponent> Projectile)
{
    public bool Redirected;
}

[ByRefEvent]
public record struct PredictProjectileRedirectEvent(EntityCoordinates Origin, Vector2 Velocity, Angle Rotation, Fixture Fixture)
{
    public ProjectileContinuation? Redirect;
}

public readonly record struct ProjectileContinuation(EntityCoordinates Origin, Vector2 Velocity, Angle Turn, float Time);
