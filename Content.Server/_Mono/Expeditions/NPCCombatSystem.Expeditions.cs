using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Examine;
using Content.Server.Movement.Components;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCCombatSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private ExamineSystem _examine = default!;
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private RequireProjectileTargetSystem _targeting = default!;

    private HashSet<EntityUid> _lane = new();
    private EntityQuery<ExpeditionSoldierComponent> _soldiers;

    public float VisionRadius(EntityUid uid, NPCBlackboard board, out float offset, EntityUid? gun = null)
    {
        var vision = board.GetValueOrDefault<float>(board.GetVisionRadiusKey(EntityManager), EntityManager);
        offset = 0;
        if (gun == null)
        {
            if (!_soldiers.HasComponent(uid) || !_gun.TryGetGun(uid, out var held))
                return vision;
            gun = held.Owner;
        }

        if (TryComp<EyeCursorOffsetComponent>(gun, out var scope) &&
            (!HasComp<CursorOffsetRequiresWieldComponent>(gun) ||
             TryComp<WieldableComponent>(gun, out var wieldable) && wieldable.Wielded))
            offset = Math.Max(0, scope.MaxOffset);

        return vision + offset;
    }

    public bool CanDistinguishTarget(EntityUid uid, EntityUid target)
    {
        return !_soldiers.TryGetComponent(uid, out var soldier) || _squads.CanDistinguish(uid, soldier, target);
    }

    public float ScoreExpeditionTarget(EntityUid uid, EntityUid target, float vision, ExpeditionTargetCon settings)
    {
        if (vision <= 0 || !_soldiers.TryGetComponent(uid, out var soldier))
            return 0;

        var origin = _transform.GetMapCoordinates(uid);
        var offset = _transform.GetWorldPosition(target) - origin.Position;
        var distance = offset.Length();
        if (distance > vision)
            return 0;

        var score = 1f - settings.DistanceWeight * distance / vision;
        if (soldier.Contact.IsValid() && soldier.Contact != target)
            score *= 1f - settings.SwitchPenalty;
        if (BlockedShot(uid, soldier, target, origin.MapId, origin.Position, offset, distance))
            score *= settings.BlockedScore;
        return score;
    }

    private bool BlockedShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target, MapId map,
        Vector2 origin, Vector2 direction, float length, float spacing = 0)
    {
        if (length <= float.Epsilon || FireObstruction(uid, target, map, origin, direction))
            return true;

        var aim = direction / length;
        var extent = length + soldier.BeyondTarget;
        var margin = Math.Max(Math.Max(spacing, soldier.MuzzleClearance), soldier.LaneClearance + extent * soldier.LaneSpread);
        _lane.Clear();
        _lookup.GetEntitiesIntersecting(map, Box2.FromTwoPoints(origin, origin + aim * extent).Enlarged(margin), _lane,
            LookupFlags.Dynamic | LookupFlags.Approximate);
        return FriendlyInLane(uid, soldier, origin, aim, length, spacing);
    }

    private bool ObserveExpeditionTarget(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid gun, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 position, float distance)
    {
        if (HasComp<ActorComponent>(uid) || !TryComp<HTNComponent>(uid, out var htn) ||
            !_mobs.IsAlive(target) || (MetaData(target).Flags & MetaDataFlags.InContainer) != 0 ||
            _factions.IsEntityFriendly(uid, target))
            return false;

        var vision = VisionRadius(uid, htn.Blackboard, out var bonus, gun);
        if (distance > vision || !_examine.InRangeUnOccluded(uid, target, vision) || !_squads.CanDistinguish(uid, soldier, target))
            return false;

        var now = _timing.CurTime;
        var seen = new MapCoordinates(position, xform.MapID);
        var offset = position - soldier.LastKnown.Position;
        var acquired = soldier.Contact != target;
        if (acquired)
        {
            var ready = now < soldier.AlertUntil && seen.MapId == soldier.LastKnown.MapId &&
                offset.LengthSquared() <= soldier.SearchDistance * soldier.SearchDistance;
            var aim = ready ? soldier.ReadyAimTime : soldier.AimTime;
            var fireAt = now + aim + (soldier.Squad?.Training.ReactionDelay ?? TimeSpan.Zero);
            if (fireAt > soldier.NextShot)
                soldier.NextShot = fireAt;
            if (now >= soldier.AlertUntil)
                soldier.Shots = 0;
            if (now >= soldier.NextMove)
                soldier.NextMove = now + soldier.CombatInterval * _random.NextFloat();
            soldier.Contact = target;
            soldier.LastEnemy = target;
            soldier.HeardOnly = false;
            soldier.ContactSince = now;
            if (soldier.GrenadeItem.IsValid())
                _squads.ConsiderThrow(uid, soldier);
            soldier.FiringPosition = null;
            soldier.LaneBlocked = false;
            _squads.Callout(uid, soldier, ExpeditionCall.Contact, seen);
        }

        soldier.LastDirection = !acquired && offset.LengthSquared() > 0.01f ? Vector2.Normalize(offset) : Vector2.Zero;
        soldier.LastKnown = seen;
        soldier.AlertUntil = now + soldier.MemoryLifetime;
        var preferred = soldier.HoldRange + bonus;
        if (!acquired && !soldier.LaneBlocked && distance <= preferred + soldier.StepTolerance &&
            Vector2.Dot(offset, position - origin) < -distance * soldier.StepTolerance &&
            Vector2.Dot(soldier.LastStep, position - origin) > distance * soldier.StepTolerance &&
            _steeringQuery.TryGetComponent(uid, out var step) && step.Status == SteeringStatus.Moving)
        {
            _steering.Unregister(uid, step);
            soldier.NextMove = now + soldier.MoveInterval;
            soldier.ReconsiderAt = soldier.NextMove;
        }
        else if (now >= soldier.NextMove)
            AdjustPosition(uid, soldier, xform, origin, distance, vision, preferred, seen);

        return true;
    }

    private Vector2 AimExpeditionGun(Entity<GunComponent> gun, TransformComponent shooter, Vector2 origin,
        Entity<PhysicsComponent, TransformComponent> target, Vector2 position, float maxLead, out Vector2 impact)
    {
        impact = position;
        var speed = gun.Comp.ProjectileSpeedModified;
        var velocity = _physics.GetMapLinearVelocity(target, target.Comp1, target.Comp2);
        var relative = velocity - _physics.GetMapLinearVelocity(gun.Owner);
        var advantage = speed * speed - relative.LengthSquared();
        if (speed <= 0 || advantage <= 0)
            return position;

        var offset = position - origin;
        var along = Vector2.Dot(offset, relative);
        var time = Math.Min(maxLead, (along + MathF.Sqrt(along * along + advantage * offset.LengthSquared())) / advantage);
        if (shooter.GridUid is { } grid && _physicsQuery.TryGetComponent(grid, out var body))
            velocity -= _physics.GetLinearVelocity(grid, shooter.LocalPosition, body);
        impact += velocity * time;
        return position + relative * time;
    }

    private bool PrepareExpeditionShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid gun, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 impact, float distance)
    {
        var now = _timing.CurTime;
        if (now < soldier.NextShot || soldier.Contact != target || HasComp<ActorComponent>(uid))
            return false;

        if (!TryComp<HTNComponent>(uid, out var htn) || distance > VisionRadius(uid, htn.Blackboard, out _, gun) ||
            !_examine.InRangeUnOccluded(uid, target, distance + 0.1f) || !_squads.CanDistinguish(uid, soldier, target) ||
            _factions.IsEntityFriendly(uid, target) ||
            (MetaData(target).Flags & MetaDataFlags.InContainer) != 0)
        {
            soldier.NextShot = now + soldier.LaneRetry;
            return false;
        }

        var direction = impact - origin;
        var length = direction.Length();
        if (length < float.Epsilon)
            return false;

        if (!BlockedShot(uid, soldier, target, xform.MapID, origin, direction, length))
        {
            if (_steeringQuery.TryGetComponent(uid, out var route) && !route.DirectMove)
            {
                _steering.Unregister(uid, route);
                soldier.NextMove = now + soldier.MoveInterval;
            }
            soldier.LaneBlocked = false;
            return true;
        }

        if (!soldier.LaneBlocked)
            soldier.NextMove = now;
        soldier.LaneBlocked = true;
        soldier.NextShot = now + soldier.LaneRetry;
        _squads.Callout(uid, soldier, ExpeditionCall.Blocked);
        return false;
    }

    private void TrackBurst(ExpeditionSoldierComponent soldier, GunComponent gun)
    {
        var training = soldier.Squad?.Training;
        if (soldier.Shots == 0)
        {
            var size = soldier.BurstSize * (training?.BurstScale ?? 1f);
            var variation = _random.NextFloat(1 - soldier.Variation, 1 + soldier.Variation);
            soldier.BurstLimit = Math.Max(1, (int) MathF.Round(size * variation));
        }

        var spread = gun.CurrentAngle.Theta - gun.MinAngleModified.Theta;
        var range = gun.MaxAngleModified.Theta - gun.MinAngleModified.Theta;
        var threshold = range * (training?.SpreadLimit ?? 1f);
        if (++soldier.Shots < soldier.BurstLimit && (range <= 0 || spread < threshold))
            return;

        var pause = soldier.BurstPause * _random.NextFloat(1 - soldier.Variation, 1 + soldier.Variation);
        if (gun.AngleDecayModified.Theta > 0 && spread > threshold)
            pause += TimeSpan.FromSeconds((spread - threshold) / gun.AngleDecayModified.Theta);

        soldier.NextShot = gun.NextFire + pause;
        soldier.Shots = 0;
    }

    private bool FriendlyInLane(EntityUid uid, ExpeditionSoldierComponent soldier,
        Vector2 origin, Vector2 direction, float length, float spacing = 0)
    {
        foreach (var other in _lane)
        {
            if (other == uid || !_factionQuery.TryGetComponent(other, out var faction) ||
                !_factions.IsEntityFriendly(uid, (other, faction)))
                continue;

            var delta = _transform.GetWorldPosition(other) - origin;
            var distanceSquared = delta.LengthSquared();
            if (spacing > 0 && distanceSquared < spacing * spacing)
                return true;

            if (distanceSquared > soldier.MuzzleClearance * soldier.MuzzleClearance)
            {
                var along = Vector2.Dot(delta, direction);
                if (along < 0 || along > length + Math.Max(soldier.LaneClearance, soldier.BeyondTarget))
                    continue;

                var clearance = soldier.LaneClearance + along * soldier.LaneSpread;
                if ((delta - direction * along).LengthSquared() > clearance * clearance)
                    continue;

                if (along > length + soldier.LaneClearance &&
                    (!TryComp<HTNComponent>(uid, out var htn) ||
                     !_examine.InRangeUnOccluded(uid, other, VisionRadius(uid, htn.Blackboard, out _)) ||
                     !_squads.CanDistinguish(uid, soldier, other) ||
                     FireObstruction(uid, other, Transform(uid).MapID, origin, delta)))
                    continue;
            }

            if (_requireTargetQuery.TryGetComponent(other, out var required) &&
                _targeting.ShouldPassThrough((other, required), uid, false, uid))
                continue;

            return true;
        }

        return false;
    }
}
