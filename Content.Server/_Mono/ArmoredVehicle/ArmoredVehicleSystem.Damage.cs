using System.Linq;
using System.Numerics;
using Content.Server._ES.TileFires;
using Content.Server._Mono.Shuttles.Systems;
using Content.Server.Atmos;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.Atmos.Components;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Explosion;
using Content.Shared.Projectiles;
using Content.Shared.Stunnable;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Random;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem
{
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private FlammableSystem _flammable = default!;
    [Dependency] private ESTileFireSystem _fires = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedStunSystem _stun = default!;

    private record struct RamHit(Entity<ArmoredVehicleComponent> Hull, float Damage, bool Exterior, Vector2 Approach);
    private Dictionary<EntityUid, RamHit> _ramHits = new();

    private void InitializeDamage()
    {
        SubscribeLocalEvent<ArmoredVehicleComponent, StartCollideEvent>(OnCollision);
        SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(ApplyRamHits);
        SubscribeLocalEvent<ArmoredVehicleComponent, CEZLevelFallMapEvent>(OnFall);
        SubscribeLocalEvent<ArmoredVehicleComponent, CEZLevelHitEvent>(OnImpact);
        SubscribeLocalEvent<ArmoredVehicleComponent, BeforeDamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<VehicleLiningComponent, BeforeExplodeEvent>(OnInteriorBlast);
        SubscribeLocalEvent<VehicleLiningComponent, TileFireEvent>(OnHotspot);
    }

    private void OnCollision(Entity<ArmoredVehicleComponent> hull, ref StartCollideEvent args)
    {
        if (args.PointCount == 0 || !args.OurFixture.Hard || !args.OtherFixture.Hard ||
            HasComp<ProjectileComponent>(args.OtherEntity))
            return;

        var other = args.OtherEntity;
        var armored = HasComp<ArmoredVehicleComponent>(other);
        if (!armored && args.OurBody.LinearVelocity == Vector2.Zero)
            return;

        var normal = HullContact.OrientNormal(args.WorldNormal, _transform.GetWorldPosition(hull.Owner),
            _transform.GetWorldPosition(other));
        var speed = Vector2.Dot(args.OurBody.LinearVelocity - args.OtherBody.LinearVelocity, normal);
        if (!armored)
            speed = MathF.Min(speed, Vector2.Dot(args.OurBody.LinearVelocity, normal));

        if (speed < hull.Comp.MinimumRamSpeed)
            return;

        var severity = speed * speed;
        if (!armored)
            QueueRamHit(hull, other, hull.Comp.RamDamage * severity,
                approach: args.OtherBody.BodyType == BodyType.Static ? normal * speed : Vector2.Zero);

        var resistance = armored || args.OtherBody.BodyType is BodyType.Static or BodyType.Kinematic
            ? 1f
            : MathF.Min(1f, args.OtherBody.Mass / args.OurBody.Mass);
        QueueRamHit(hull, hull, hull.Comp.CrashDamage * severity * resistance,
            !armored || hull.Owner.CompareTo(other) < 0);
    }

    private void QueueRamHit(Entity<ArmoredVehicleComponent> hull, EntityUid target, float damage,
        bool exterior = true, Vector2 approach = default)
    {
        if (!_ramHits.TryGetValue(target, out var previous) || damage > previous.Damage)
            _ramHits[target] = new RamHit(hull, damage, exterior, approach);
    }

    private void ApplyRamHits(ref PhysicsUpdateAfterSolveEvent args)
    {
        foreach (var (target, (hull, amount, exterior, approach)) in _ramHits)
        {
            if (TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
                continue;

            var self = target == hull.Owner;
            if (self && _timing.CurTime >= hull.Comp.NextCrashSound)
            {
                hull.Comp.NextCrashSound = _timing.CurTime + hull.Comp.CrashSoundDelay;
                if (exterior)
                    PlayBoth(hull, hull.Comp.CrashSound);
                else if (Exists(hull.Comp.Shell))
                    _audio.PlayPvs(hull.Comp.CrashSound, hull.Comp.Shell);
            }

            var damage = new DamageSpecifier();
            damage.DamageDict["Blunt"] = amount;
            if (approach != Vector2.Zero)
                damage.DamageDict["Structural"] = amount * hull.Comp.StructuralRamMultiplier;

            var origin = self ? hull.Owner : hull.Comp.Driver ?? hull.Owner;
            var applied = _damage.TryChangeDamage(target, damage, origin: origin, tool: hull.Owner);
            if (self)
                continue;

            if (!TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target))
                _stun.TryKnockdown(target, hull.Comp.RamKnockdown, true);
            else if (approach != Vector2.Zero && applied?.DamageDict.ContainsKey("Structural") == true)
                CarryThroughBreach(hull, target, approach);
        }
        _ramHits.Clear();
    }

    private void CarryThroughBreach(Entity<ArmoredVehicleComponent> hull, EntityUid target, Vector2 approach)
    {
        if (!TryComp<PhysicsComponent>(hull, out var body) || EntityManager.IsQueuedForDeletion(hull))
            return;

        if (!TerminatingOrDeleted(target) && TryComp<PhysicsComponent>(target, out var obstacle))
            _physics.SetCanCollide(target, false, dirty: false, body: obstacle);

        var speed = approach.Length();
        var normal = approach / speed;
        var missing = speed * hull.Comp.BreachSpeedFraction - Vector2.Dot(body.LinearVelocity, normal);
        if (missing > 0f)
            _physics.SetLinearVelocity(hull, body.LinearVelocity + normal * missing, body: body);
    }

    private void OnInteriorBlast(Entity<VehicleLiningComponent> lining, ref BeforeExplodeEvent args)
    {
        if (ReferenceEquals(lining.Comp.LastBlast, args.Damage) || !TryHull(lining, out var hull) ||
            EntityManager.IsQueuedForDeletion(hull))
            return;

        lining.Comp.LastBlast = args.Damage;
        _damage.TryChangeDamage(hull, args.Damage * lining.Comp.BlastFraction, origin: hull, ignoreGlobalModifiers: true);
    }

    private void OnHotspot(Entity<VehicleLiningComponent> lining, ref TileFireEvent args)
    {
        if (args.Volume > 0 && TryHull(lining, out var hull))
            hull.Comp.HotspotExposed = true;
    }

    private void CheckCabinFire(Entity<ArmoredVehicleComponent> hull, EntityUid map)
    {
        var stacks = hull.Comp.HotspotExposed ? 1f : 0f;
        hull.Comp.HotspotExposed = false;
        var children = Transform(map).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (TryComp<FlammableComponent>(child, out var fire) && fire.OnFire && Transform(child).Anchored)
                stacks += fire.FireStacks;
        }

        if (stacks <= 0)
        {
            if (hull.Comp.Smoke is { } smoke)
            {
                QueueDel(smoke);
                hull.Comp.Smoke = null;
            }
            return;
        }

        if (!Exists(hull.Comp.Smoke))
        {
            hull.Comp.Smoke = SpawnAttachedTo(hull.Comp.FireSmoke, new EntityCoordinates(hull, hull.Comp.SmokeOffset));
            PlayCabin(hull, hull.Comp.FireAlarm);
        }
        var damage = new DamageSpecifier();
        damage.DamageDict["Heat"] = hull.Comp.HeatPerFireStack * stacks;
        _damage.TryChangeDamage(hull, damage, origin: hull);
    }

    private void IgniteCabin(Entity<ArmoredVehicleComponent> hull, EntityUid? origin)
    {
        var map = EnsureCabin(hull);
        var plant = hull.Comp.Plant;
        if (_random.Prob(hull.Comp.EngineFireChance) && TryComp<FlammableComponent>(plant, out var engine) && !engine.OnFire)
        {
            _flammable.Ignite(plant, hull, engine, origin);
            return;
        }

        var tile = new EntityCoordinates(map, _random.Next(3) + 0.5f, _random.Next(2) + 0.5f);
        _fires.TryDoTileFire(tile, origin);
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

        PlayBoth(hull, hull.Comp.CrashSound);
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
        if (hull.Comp.Interior != null && _timing.CurTime >= hull.Comp.NextHitSound &&
            (args.OriginFlag == DamageableSystem.DamageOriginFlag.Explosion || HasComp<ProjectileComponent>(args.Tool)))
        {
            hull.Comp.NextHitSound = _timing.CurTime + hull.Comp.HitSoundDelay;
            _audio.PlayPvs(through ? hull.Comp.PenetrationSound : hull.Comp.HitSound, hull.Comp.Shell);
        }

        if (!through && (amount <= hull.Comp.ImpactThreshold || penetration <= 0))
        {
            args.Cancelled = true;
            return;
        }

        if (amount > hull.Comp.ImpactThreshold && _random.Prob(hull.Comp.IgnitionChance))
            IgniteCabin(hull, args.Origin);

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
