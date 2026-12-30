using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server._Mono.FireControl;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.Projectiles;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.NPC;
using Content.Shared.NPC.Components;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.StatusEffect;
using Content.Shared.Turrets;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Server.NPC.Systems;

public enum DeckFire : byte
{
    None,
    Standard,
    RangeLimited,
    Stun,
}

public sealed partial class NPCCombatSystem
{
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private ProjectileSystem _projectiles = default!;
    [Dependency] private TurretTargetSettingsSystem _turretSettings = default!;
    [Dependency] private StatusEffectsSystem _effects = default!;

    private HashSet<Entity<NpcFactionMemberComponent>> _deckCandidates = new();

    internal bool NearbyDeckShooter(EntityUid uid, TransformComponent shooter, TransformComponent player, float range)
    {
        return shooter.MapUid is { } map && player.MapUid is { } other &&
               TryComp<CEZMapComponent>(map, out var source) && TryComp<CEZMapComponent>(other, out var destination) &&
               source.NetworkUid.IsValid() && source.NetworkUid == destination.NetworkUid &&
               Math.Abs(source.Depth - destination.Depth) == 1 &&
               Vector2.DistanceSquared(_transform.GetWorldPosition(shooter), _transform.GetWorldPosition(player)) <= range * range &&
               (_soldiers.HasComponent(uid) || _gun.TryGetGun(uid, out _));
    }

    private float DeckRange(EntityUid uid, NPCBlackboard board, DeckFire mode, EntityUid weapon)
    {
        var vision = VisionRadius(uid, board, out _, weapon);
        if (mode != DeckFire.Standard)
            vision = Math.Min(vision, board.GetValueOrDefault<float>("RangedRange", EntityManager));

        if (!_gun.TryNextShootPrototype(weapon, out var ammo))
            return vision;

        var bullet = _gun.GetBulletPrototype(ammo);
        if (bullet.TryComp<HitscanBasicRaycastComponent>(out var ray, Factory))
            return Math.Min(vision, ray.MaxDistance);

        return bullet.HasComp<ProjectileComponent>(Factory) || bullet.HasComp<HitscanAmmoComponent>(Factory) ? vision : 0;
    }

    internal EntityUid FindDeckTarget(NPCBlackboard board, DeckFire mode)
    {
        var uid = board.GetValue<EntityUid>(NPCBlackboard.Owner);
        var xform = Transform(uid);
        if (xform.MapUid is not { } map || !TryComp<CEZMapComponent>(map, out var level) || !level.NetworkUid.IsValid() ||
            HasComp<ActorComponent>(uid) || _squads.Blinded(uid) || !_factionQuery.HasComponent(uid))
            return default;

        var soldier = _soldiers.CompOrNull(uid);
        var weapon = _gun.TryGetGun(uid, out var gun) ? gun.Owner : soldier?.SlungGun ?? default;
        if (!weapon.IsValid() || !HasComp<GunComponent>(weapon) || HasComp<FireControllableComponent>(weapon) ||
            soldier != null && (soldier.Crossing || _squads.ShouldWithdraw(uid, soldier)))
            return default;

        var range = DeckRange(uid, board, mode, weapon);
        if (range <= 0)
            return default;

        var origin = _transform.GetMapCoordinates(xform);
        var best = EntityUid.Invalid;
        var closest = range * range;
        for (var step = -1; step <= 1; step += 2)
        {
            if (!_levels.TryMapOffset((map, level), step, out var neighbor, out var adjacent) ||
                neighbor.Comp.NetworkUid != level.NetworkUid || neighbor.Comp.Depth != level.Depth + step ||
                _map.IsPaused((neighbor.Owner, adjacent)))
                continue;

            _lookup.GetEntitiesInRange(new MapCoordinates(origin.Position, adjacent.MapId), range, _deckCandidates,
                LookupFlags.Uncontained | LookupFlags.Approximate);
            foreach (var (target, _) in _deckCandidates)
            {
                var point = _transform.GetMapCoordinates(target);
                var distance = Vector2.DistanceSquared(origin.Position, point.Position);
                if (distance > closest || point.MapId != adjacent.MapId || !DeckEnemy(uid, target, mode) ||
                    !DeckLine(uid, soldier, target, map, neighbor.Owner, step > 0, origin, point, out _))
                    continue;

                closest = distance;
                best = target;
            }
            _deckCandidates.Clear();
        }
        return best;
    }

    private bool DeckEnemy(EntityUid uid, EntityUid target, DeckFire mode)
    {
        if (!_mobs.IsAlive(target) || !_physicsQuery.HasComponent(target) ||
            (MetaData(target).Flags & MetaDataFlags.InContainer) != 0 || !_factionQuery.TryComp(uid, out var self) ||
            !_factionQuery.TryComp(target, out var other) || _factions.IsEntityFriendly((uid, self), (target, other)) ||
            _factions.IsIgnored(uid, target))
            return false;

        var hostiles = self.HostileFactions;
        var exceptions = CompOrNull<FactionExceptionComponent>(uid)?.Hostiles;
        return (hostiles.Overlaps(other.Factions) || exceptions?.Contains(target) == true) &&
               (mode != DeckFire.Stun || !_effects.HasStatusEffect(target, "Stun")) &&
               (!TryComp<TurretTargetSettingsComponent>(uid, out var settings) || _turretSettings.EntityIsTargetForTurret((uid, settings), target));
    }

    private bool DeckLine(EntityUid uid, ExpeditionSoldierComponent? soldier, EntityUid target, EntityUid source,
        EntityUid anchor, bool up, MapCoordinates from, MapCoordinates to, out SharedProjectileSystem.ZShot shot)
    {
        shot = default;
        var offset = to.Position - from.Position;
        var length = offset.Length();
        if (!float.IsFinite(length) || length <= PhysicsConstants.LinearSlop)
            return false;

        var opening = from.Position + offset * 0.5f;
        shot = new(source, anchor, up, from.Position, opening, offset / length);
        if (_projectiles.GetZShotDestination(shot, shot.Direction) is not { } exit || exit.MapId != to.MapId ||
            !_examine.InRangeUnOccluded(from, new MapCoordinates(opening, from.MapId), length, uid, static (ent, owner) => ent == owner, false) ||
            !_examine.InRangeUnOccluded(to, exit, length, target, static (ent, enemy) => ent == enemy, false))
            return false;

        if (soldier != null)
            return _squads.CanIdentify(uid, soldier, target) &&
                   !BlockedShot(uid, soldier, target, from.MapId, from.Position, opening - from.Position, length * 0.5f, firing: true) &&
                   !BlockedShot(uid, soldier, target, to.MapId, opening, to.Position - opening, length * 0.5f,
                       firing: true, traveled: length * 0.5f);

        return ClearDeckSegment(uid, target, from, opening) && ClearDeckSegment(uid, target, to, opening);
    }

    private bool ClearDeckSegment(EntityUid uid, EntityUid target, MapCoordinates point, Vector2 opening)
    {
        var hits = _rays.CastRay(point.MapId, point.Position, opening - point.Position,
            new QueryFilter { MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.BulletImpassable) });
        foreach (var hit in hits.Results)
        {
            if (hit.Entity != uid && hit.Entity != target)
                return false;
        }
        return true;
    }

    private void UpdateDeckFire(EntityUid uid, NPCRangedCombatComponent ranged, Entity<GunComponent> gun,
        TransformComponent shooter, TransformComponent enemy, PhysicsComponent body, float frameTime)
    {
        var target = ranged.Target;
        var soldier = _soldiers.CompOrNull(uid);
        if (shooter.MapUid is not { } source || enemy.MapUid is not { } anchor || source == anchor ||
            HasComp<ActorComponent>(uid) || !HasComp<ActiveNPCComponent>(uid) || !TryComp<HTNComponent>(uid, out var htn) ||
            ranged.DeckGun.IsValid() && ranged.DeckGun != gun.Owner || HasComp<FireControllableComponent>(gun) ||
            soldier != null && (soldier.Crossing || _squads.ShouldWithdraw(uid, soldier)))
        {
            ranged.Status = CombatStatus.TargetUnreachable;
            return;
        }

        var now = _timing.CurTime;
        var from = _transform.GetMapCoordinates(shooter);
        var point = _transform.GetMapCoordinates(enemy);
        var distance = Vector2.Distance(from.Position, point.Position);
        ranged.ShootAccumulator += frameTime;
        ranged.LOSAccumulator -= frameTime;
        var ready = ranged.TargetInLOS && Enabled && _gun.CanShoot(gun.Comp) && ranged.ShootAccumulator >= ranged.ShootDelay &&
                    (soldier == null || now >= soldier.NextShot || gun.Comp.BurstActivated);
        if (ready)
        {
            ready = _rotate.TryRotateTo(uid, (point.Position - from.Position).ToWorldAngle(), frameTime, ranged.AccuracyThreshold,
                ranged.RotationSpeed?.Theta ?? double.MaxValue, shooter);
        }

        if (ranged.LOSAccumulator > 0 && !ready)
            return;

        if (distance > DeckRange(uid, htn.Blackboard, ranged.DeckFire, gun.Owner) || _map.IsPaused(anchor) ||
            _squads.Blinded(uid) || !DeckEnemy(uid, target, ranged.DeckFire) ||
            !TryComp<CEZMapComponent>(source, out var level) || !TryComp<CEZMapComponent>(anchor, out var adjacent) ||
            !level.NetworkUid.IsValid() || level.NetworkUid != adjacent.NetworkUid || Math.Abs(adjacent.Depth - level.Depth) != 1 ||
            !DeckLine(uid, soldier, target, source, anchor, adjacent.Depth > level.Depth, from, point, out var plan))
        {
            ranged.Status = CombatStatus.TargetUnreachable;
            ranged.TargetInLOS = false;
            return;
        }

        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(gun.Owner, ref ammo);
        if (ammo.Count == 0 && !_rechargeQuery.HasComponent(gun))
        {
            ranged.Status = CombatStatus.NoWeapon;
            return;
        }

        if (!ranged.TargetInLOS)
        {
            if (ranged.SoundTargetInLOS != null)
                _audio.PlayPvs(ranged.SoundTargetInLOS, uid);
            if (soldier != null)
            {
                soldier.ContactSince = now;
                soldier.Shots = 0;
                var delay = soldier.AimTime + (soldier.Squad?.Training.ReactionDelay ?? TimeSpan.Zero);
                if (soldier.NextShot < now + delay)
                    soldier.NextShot = now + delay;
            }
        }
        if (soldier != null)
            SampleAim(soldier, shooter, point.Position, now, !ranged.TargetInLOS);
        ranged.TargetInLOS = true;
        ranged.LOSAccumulator = UnoccludedCooldown;
        if (!ready || ammo.Count == 0)
            return;

        var aim = soldier == null
            ? point.Position + body.LinearVelocity * (distance / ShootSpeed)
            : AimExpeditionGun(gun, soldier, shooter, from.Position, out _);
        if (aim != point.Position &&
            !DeckLine(uid, soldier, target, source, anchor, plan.Up, from, new MapCoordinates(aim, point.MapId), out plan))
        {
            if (soldier != null)
                soldier.NextShot = now + soldier.LaneRetry;
            return;
        }

        ranged.DeckShot = plan;
        ranged.DeckGun = gun.Owner;
        var previous = gun.Comp.LastFire;
        _gun.AttemptShoot(uid, gun.Owner, gun.Comp, new EntityCoordinates(source, plan.Aim), target);
        if (soldier != null && previous != gun.Comp.LastFire)
            TrackBurst(soldier, gun.Comp);
    }

    private void OnDeckGunLost(EntityUid uid, NPCRangedCombatComponent ranged, Content.Shared.Hands.DidUnequipHandEvent args)
    {
        if (ranged.DeckGun != args.Unequipped)
            return;

        EndDeckBurst(ranged);
        ranged.Status = CombatStatus.NoWeapon;
    }

    private void EndDeckBurst(NPCRangedCombatComponent ranged)
    {
        var weapon = ranged.DeckGun;
        var plan = ranged.DeckShot;
        ranged.DeckGun = default;
        ranged.DeckShot = null;
        if (!TryComp<GunComponent>(weapon, out var gun) ||
            plan is not { } shot || gun.ShootCoordinates != new EntityCoordinates(shot.Source, shot.Aim))
            return;

        gun.ShootCoordinates = null;
        gun.Target = null;
        if (!gun.BurstActivated)
            return;

        gun.BurstActivated = false;
        gun.BurstShotsCount = 0;
        DirtyField(weapon, gun, nameof(GunComponent.BurstActivated));
        DirtyField(weapon, gun, nameof(GunComponent.BurstShotsCount));
    }
}
