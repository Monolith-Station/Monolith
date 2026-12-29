using System.Linq;
using System.Numerics;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Projectiles;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem
{
    [Dependency] private DamageableSystem _damage = default!;

    private void InitializeDamage()
    {
        SubscribeLocalEvent<ArmoredVehicleComponent, CEZLevelFallMapEvent>(OnFall);
        SubscribeLocalEvent<ArmoredVehicleComponent, CEZLevelHitEvent>(OnImpact);
        SubscribeLocalEvent<ArmoredVehicleComponent, BeforeDamageChangedEvent>(OnDamage);
    }

    private IEnumerable<EntityUid> Contents(EntityUid map)
    {
        var children = Transform(map).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (!Transform(child).Anchored)
                yield return child;
            else if (TryComp<StrapComponent>(child, out var seat))
            {
                foreach (var occupant in seat.BuckledEntities)
                    yield return occupant;
            }
        }
    }

    private void OnFall(Entity<ArmoredVehicleComponent> hull, ref CEZLevelFallMapEvent args)
    {
        hull.Comp.LevelsFallen++;
    }

    private void OnImpact(Entity<ArmoredVehicleComponent> hull, ref CEZLevelHitEvent args)
    {
        var levels = hull.Comp.LevelsFallen;
        hull.Comp.LevelsFallen = 0;
        if (levels < 2)
            return;

        var amount = hull.Comp.FallDamage * MathF.Pow(hull.Comp.FallMultiplier, levels - 2);
        var damage = new DamageSpecifier();
        damage.DamageDict["Blunt"] = (int) MathF.Min(amount, _destructible.DestroyedAt(hull).Float());
        if (hull.Comp.Interior is { } map && !TerminatingOrDeleted(map))
        {
            foreach (var entity in Contents(map).ToArray())
                _damage.TryChangeDamage(entity, damage, origin: hull);
        }
        _damage.TryChangeDamage(hull, damage, origin: hull);
    }

    private void OnDamage(Entity<ArmoredVehicleComponent> hull, ref BeforeDamageChangedEvent args)
    {
        if (args.Cancelled || !args.Damage.AnyPositive() || args.Origin == hull.Owner)
            return;

        var penetration = args.OriginFlag == DamageableSystem.DamageOriginFlag.Explosion
            ? hull.Comp.BlastPenetration
            : TryComp<ProjectileComponent>(args.Tool, out var round) ? round.ArmorPenetration : 0;
        var amount = args.Damage.GetTotal().Float();
        var through = hull.Comp.CanPenetrate(amount, penetration);
        if (!through && (amount <= hull.Comp.ImpactThreshold || penetration <= 0))
        {
            args.Cancelled = true;
            return;
        }

        if (hull.Comp.Interior is not { } map || TerminatingOrDeleted(map))
            return;

        var targets = Contents(map).Where(uid => HasComp<DamageableComponent>(uid)).ToArray();
        if (targets.Length == 0)
            return;

        var fragments = new DamageSpecifier();
        var fraction = through ? hull.Comp.PenetratingSpallFraction : hull.Comp.SpallFraction;
        fragments.DamageDict["Piercing"] = amount * fraction / targets.Length;
        foreach (var target in targets)
            _damage.TryChangeDamage(target, fragments, origin: args.Origin);

        if (!through || !TryComp<PhysicsComponent>(args.Tool, out var bullet))
            return;

        var angle = Direction.East.ToAngle() - _transform.GetWorldRotation(hull.Owner);
        var direction = angle.RotateVec(bullet.LinearVelocity);
        var entry = angle.RotateVec(_transform.GetWorldPosition(args.Tool.Value) - _transform.GetWorldPosition(hull.Owner));
        if (direction.LengthSquared() < 0.001f)
            return;

        direction = Vector2.Normalize(direction);
        var first = float.MaxValue;
        EntityUid? hit = null;
        foreach (var target in targets)
        {
            var center = _transform.GetWorldPosition(target) - new Vector2(2, 1);
            var delta = center * new Vector2(hull.Comp.RampOffset.Y / 2, hull.Comp.HatchOffset.X) - entry;
            var distance = Vector2.Dot(delta, direction);
            if (distance < 0 || distance >= first || (delta - direction * distance).LengthSquared() > 0.5f)
                continue;

            hit = target;
            first = distance;
        }
        if (hit != null)
            _damage.TryChangeDamage(hit, args.Damage, armorPenetration: penetration, origin: args.Origin, tool: args.Tool);
    }
}
