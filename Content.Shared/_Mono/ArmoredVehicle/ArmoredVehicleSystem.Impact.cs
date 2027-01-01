using System.Numerics;
using Content.Shared.Damage;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Robust.Shared.Network;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public bool TryGetImpact(ArmoredHullComponent hull, ref StartCollideEvent args, bool armored,
        out Vector2 normal, out float speed)
    {
        normal = args.WorldNormal;
        speed = 0f;
        if (args.PointCount == 0 || !args.OurFixture.Hard || !args.OtherFixture.Hard ||
            args.OtherFixture.CollisionMask == (int) CollisionGroup.AmphibiousHull ||
            (!armored && args.OurBody.LinearVelocity == Vector2.Zero) || HasComp<ProjectileComponent>(args.OtherEntity))
            return false;

        var offset = _transform.GetWorldPosition(args.OtherEntity) - _transform.GetWorldPosition(args.OurEntity);
        if (Vector2.Dot(offset, normal) < 0f)
            normal = -normal;

        speed = Vector2.Dot(args.OurBody.LinearVelocity - args.OtherBody.LinearVelocity, normal);
        if (!armored)
            speed = MathF.Min(speed, Vector2.Dot(args.OurBody.LinearVelocity, normal));

        return speed >= hull.MinimumRamSpeed;
    }

    public static DamageSpecifier RamDamage(ArmoredHullComponent hull, float amount, bool structural)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict["Blunt"] = amount;
        if (structural)
            damage.DamageDict["Structural"] = amount * hull.StructuralRamMultiplier;
        return damage;
    }

    public void CarryThroughBreach(Entity<ArmoredHullComponent> hull, EntityUid target, Vector2 approach)
    {
        if (!TryComp<PhysicsComponent>(hull, out var body) || EntityManager.IsQueuedForDeletion(hull))
            return;

        if (!TerminatingOrDeleted(target) && TryComp<PhysicsComponent>(target, out var obstacle))
            _physics.SetCanCollide(target, false, dirty: _net.IsClient, body: obstacle);

        var speed = approach.Length();
        var normal = approach / speed;
        var missing = speed * hull.Comp.BreachSpeedFraction - Vector2.Dot(body.LinearVelocity, normal);
        if (missing > 0f)
            _physics.SetLinearVelocity(hull, body.LinearVelocity + normal * missing, body: body);
    }
}
