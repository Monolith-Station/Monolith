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
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Map;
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

    internal (EntityUid Target, float Range) Counterfire(EntityUid uid)
    {
        if (!_soldiers.TryGetComponent(uid, out var soldier) || soldier.CounterfireUntil <= _timing.CurTime ||
            soldier.Senses is not { } senses || TerminatingOrDeleted(soldier.CounterfireTarget))
            return default;

        return (soldier.CounterfireTarget, senses.CounterfireRange);
    }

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

    private float EngagementRange(EntityUid uid, NPCBlackboard board, EntityUid gun, EntityUid target, out float bonus)
    {
        var vision = VisionRadius(uid, board, out bonus, gun);
        var counter = Counterfire(uid);
        return target == counter.Target ? Math.Max(vision, counter.Range) : vision;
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
        var point = _transform.GetMapCoordinates(target);
        if (point.MapId != origin.MapId)
            return 0;

        var offset = point.Position - origin.Position;
        var distance = offset.Length();
        if (distance > vision)
            return 0;

        var threats = soldier.Threats;
        var now = _timing.CurTime;
        for (var i = threats.Count - 1; i >= 0; i--)
        {
            if (threats[i].Until <= now || threats[i].Enemy == target)
                threats.RemoveAt(i);
        }
        if (threats.Count == 12)
            threats.RemoveAt(0);
        if (Transform(uid).GridUid is { } grid)
            threats.Add((target, _transform.ToCoordinates(grid, new MapCoordinates(origin.Position + offset, origin.MapId)), now + soldier.ThreatMemory));

        var score = 1f - settings.DistanceWeight * distance / vision;
        if (soldier.Assault is { } assault && soldier.FocusTarget == target && now < soldier.ReportUntil)
            score = Math.Min(1, score + assault.FocusBonus);
        else if (soldier.Contact.IsValid() && soldier.Contact != target)
            score *= 1f - settings.SwitchPenalty;
        if (BlockedShot(uid, soldier, target, origin.MapId, origin.Position, offset, distance))
            score *= settings.BlockedScore;
        return score;
    }

    private bool BlockedShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target, MapId map,
        Vector2 origin, Vector2 direction, float length, float spacing = 0, bool firing = false, float traveled = 0)
    {
        if (length <= float.Epsilon || FireObstruction(uid, target, map, origin, direction) ||
            firing && ClipsCover(uid, soldier, target, map, origin, direction))
            return true;

        var aim = direction / length;
        var extent = length + soldier.BeyondTarget;
        var margin = Math.Max(Math.Max(spacing, soldier.MuzzleClearance), soldier.LaneClearance + (traveled + extent) * soldier.LaneSpread);
        _lane.Clear();
        _lookup.GetEntitiesIntersecting(map, Box2.FromTwoPoints(origin, origin + aim * extent).Enlarged(margin), _lane,
            LookupFlags.Dynamic | LookupFlags.Approximate);
        return FriendlyInLane(uid, soldier, origin, aim, length, spacing, traveled);
    }

    private bool ObserveExpeditionTarget(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid gun, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 position, float distance, bool tracking)
    {
        if (HasComp<ActorComponent>(uid) || !TryComp<HTNComponent>(uid, out var htn) ||
            !_mobs.IsAlive(target) || (MetaData(target).Flags & MetaDataFlags.InContainer) != 0 ||
            _factions.IsEntityFriendly(uid, target))
            return false;

        var vision = EngagementRange(uid, htn.Blackboard, gun, target, out var bonus);
        if (distance > vision || !_examine.InRangeUnOccluded(uid, target, vision) || !_squads.CanDistinguish(uid, soldier, target))
            return false;

        var now = _timing.CurTime;
        var seen = new MapCoordinates(position, xform.MapID);
        var offset = position - soldier.LastKnown.Position;
        var acquired = !tracking || soldier.Contact != target || (now - soldier.LastSample).TotalSeconds > 2 * UnoccludedCooldown;
        SampleAim(soldier, xform, position, now, acquired);
        _squads.WatchWeapon(soldier, target, acquired);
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
            soldier.Pursuit = null;
            soldier.Contact = target;
            soldier.LastEnemy = target;
            soldier.HeardOnly = false;
            soldier.HeardDoor = null;
            soldier.CheckDoorAt = default;
            soldier.ContactSince = now;
            soldier.RequestedBreach = false;
            soldier.AssaultUntil = default;
            _squads.ConsiderAvoidance(uid, soldier, now);
            if (soldier.GrenadeItem.IsValid() && now >= soldier.DefensiveUntil)
                _squads.ConsiderThrow(uid, soldier);
            soldier.FiringPosition = null;
            soldier.LaneBlocked = false;
            _squads.Callout(uid, soldier, ExpeditionCall.Contact, seen);
        }

        soldier.LastDirection = !acquired && offset.LengthSquared() > 0.01f ? Vector2.Normalize(offset) : Vector2.Zero;
        if (!soldier.RequestedBreach && now >= soldier.DefensiveUntil && now >= soldier.ContactSince + soldier.CalloutInterval && now >= soldier.NextCallout &&
            soldier.Squad is { Members.Count: > 1 } squad && (soldier.LaneBlocked || now < soldier.UnderFireUntil ||
                TryComp<GunComponent>(gun, out var firearm) && firearm.LastFire > soldier.ContactSince))
        {
            soldier.RequestedBreach = true;
            foreach (var ally in squad.Members)
            {
                if (ally == uid || !_soldiers.TryGetComponent(ally, out var other) || !other.ChargeItem.IsValid() ||
                    other.Breach != null || other.Contact.IsValid() || !_mobs.IsAlive(ally))
                    continue;
                _squads.Callout(uid, soldier, ExpeditionCall.Contact, seen);
                break;
            }
        }
        soldier.LastKnown = seen;
        _squads.MarkLane(soldier, target, xform.GridUid, seen);
        if (soldier.GrenadeItem.IsValid() && soldier.Grenade?.CornerRadius > 0 && xform.GridUid is { } grid)
        {
            soldier.GrenadeContact = _transform.ToCoordinates(grid, seen);
            soldier.GrenadeSeen = now;
        }
        soldier.AlertUntil = now + soldier.MemoryLifetime;
        if (soldier.ReturnStairs is { Count: > 0 })
            soldier.StairAwakeUntil = soldier.AlertUntil + soldier.StairTimeout + soldier.StairRetry;
        var preferred = soldier.HoldRange + bonus;
        if (soldier.Assault == null && !acquired && !soldier.LaneBlocked && distance <= preferred + soldier.StepTolerance &&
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

    private void SampleAim(ExpeditionSoldierComponent soldier, TransformComponent shooter, Vector2 position,
        TimeSpan now, bool acquired)
    {
        var grid = shooter.GridUid ?? EntityUid.Invalid;
        if (grid.IsValid())
            position = Vector2.Transform(position, _transform.GetInvWorldMatrix(grid));

        var elapsed = (float) (now - soldier.LastSample).TotalSeconds;
        var velocity = Vector2.Zero;
        if (!acquired && soldier.AimGrid == grid && elapsed > 0)
        {
            velocity = (position - soldier.SamplePosition) / elapsed;
            if (velocity.LengthSquared() > soldier.TrackingSpeed * soldier.TrackingSpeed)
                velocity = Vector2.Normalize(velocity) * soldier.TrackingSpeed;
        }

        soldier.AimGrid = grid;
        soldier.LastSample = now;
        soldier.SamplePosition = position;
        soldier.EstimatedVelocity = velocity * (soldier.Squad?.Training.LeadFraction ?? 1f);
        if (acquired || now >= soldier.CorrectAimAt)
        {
            soldier.AimBias = _random.NextFloat(-1f, 1f);
            soldier.CorrectAimAt = now + soldier.CorrectionInterval;
        }
    }

    private Vector2 AimExpeditionGun(Entity<GunComponent> gun, ExpeditionSoldierComponent soldier,
        TransformComponent shooter, Vector2 origin, out Vector2 impact)
    {
        var now = _timing.CurTime;
        var position = soldier.SamplePosition;
        var velocity = soldier.EstimatedVelocity;
        var motion = _physics.GetMapLinearVelocity(gun.Owner);
        if (soldier.AimGrid.IsValid())
        {
            var matrix = _transform.GetWorldMatrix(soldier.AimGrid);
            position = Vector2.Transform(position, matrix);
            velocity = Vector2.TransformNormal(velocity, matrix);
            if (_physicsQuery.TryGetComponent(soldier.AimGrid, out var body))
                motion -= _physics.GetLinearVelocity(soldier.AimGrid, shooter.LocalPosition, body);
        }

        var elapsed = (float) (now - soldier.LastSample).TotalSeconds;
        var offset = position + velocity * elapsed - origin;
        var speed = gun.Comp.ProjectileSpeedModified;
        var range = offset.Length();
        var flight = speed > 0 ? Math.Min(soldier.MaxLeadTime, range / speed) : 0;
        var unsettled = soldier.SettleTime <= TimeSpan.Zero ? 0 :
            1f - (float) Math.Clamp((now - soldier.ContactSince) / soldier.SettleTime, 0, 1);
        var lateral = new Vector2(-offset.Y, offset.X);
        var crossing = MathF.Abs(Vector2.Dot(velocity, lateral)) / Math.Max(range, float.Epsilon);
        var moving = soldier.TrackingSpeed > 0 ? Math.Clamp((motion.Length() + crossing) / soldier.TrackingSpeed, 0, 1) : 0;
        var deviation = soldier.AimDeviation * (1 + unsettled) + soldier.MovingDeviation * moving;
        var error = soldier.AimBias * deviation * (soldier.Squad?.Training.AimScale ?? 1f);
        impact = origin + offset + velocity * flight + lateral * error;
        return impact - motion * flight;
    }

    private bool PrepareExpeditionShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid gun, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 impact, Vector2 position, ref Vector2 aim, float distance)
    {
        var now = _timing.CurTime;
        if (now < soldier.NextShot || soldier.Contact != target || HasComp<ActorComponent>(uid))
            return false;

        if (!TryComp<HTNComponent>(uid, out var htn) || distance > EngagementRange(uid, htn.Blackboard, gun, target, out _) ||
            !_examine.InRangeUnOccluded(uid, target, distance + 0.1f) || !_squads.CanDistinguish(uid, soldier, target) ||
            _factions.IsEntityFriendly(uid, target) ||
            (MetaData(target).Flags & MetaDataFlags.InContainer) != 0)
        {
            soldier.NextShot = now + soldier.LaneRetry;
            return false;
        }

        if (distance <= soldier.FullAutoRange && TryComp<GunComponent>(gun, out var automatic) &&
            automatic.SelectedMode != SelectiveFire.FullAuto && (automatic.AvailableModes & SelectiveFire.FullAuto) != 0)
        {
            _gun.CycleFire(gun, automatic, uid);
            if (automatic.SelectedMode != SelectiveFire.FullAuto)
                _gun.CycleFire(gun, automatic, uid);
            return false;
        }

        var direction = impact - origin;
        var length = direction.Length();
        if (length < float.Epsilon)
            return false;

        var clear = !BlockedShot(uid, soldier, target, xform.MapID, origin, direction, length, firing: true);
        if (!clear && distance > soldier.ShotRadius)
        {
            var center = position - origin;
            var edge = new Vector2(-center.Y, center.X) * (soldier.ShotRadius / distance);
            if (soldier.AimBias < 0)
                edge = -edge;
            foreach (var alternate in (ReadOnlySpan<Vector2>) [center + edge, center - edge])
            {
                if (Vector2.Dot(alternate, direction) <= 0 ||
                    BlockedShot(uid, soldier, target, xform.MapID, origin, alternate, alternate.Length(), firing: true))
                    continue;
                aim += alternate - direction;
                clear = true;
                break;
            }
        }

        if (clear)
        {
            if (_steeringQuery.TryGetComponent(uid, out var route) && !route.DirectMove)
            {
                _steering.Unregister(uid, route);
                soldier.NextMove = now + soldier.MoveInterval;
            }
            soldier.LaneBlocked = false;
            return true;
        }

        if (TryComp<MeleeWeaponComponent>(gun, out var stock) && distance <= stock.Range && stock.NextAttack <= now &&
            HasComp<AltFireMeleeComponent>(gun) && TryComp<GunComponent>(gun, out var weapon) && weapon.NextFire <= now &&
            _interaction.InRangeUnobstructed(uid, target, stock.Range) && _melee.AttemptLightAttack(uid, gun, stock, target))
        {
            soldier.NextShot = stock.NextAttack;
            soldier.NextMove = now;
            return false;
        }

        if (!soldier.LaneBlocked)
            soldier.NextMove = now;
        soldier.LaneBlocked = true;
        soldier.NextShot = now + soldier.LaneRetry;
        _squads.Callout(uid, soldier, ExpeditionCall.Blocked);
        return false;
    }

    internal bool SuppressLane(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid)
    {
        var now = _timing.CurTime;
        if (!Enabled || soldier.LaneRounds <= 0 || now >= soldier.SuppressUntil || soldier.Lane.EntityId != grid ||
            soldier.Contact.IsValid() || soldier.HeardOnly || soldier.Covering != null || now < soldier.HoldUntil ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || !_gun.TryGetGun(uid, out var gun) ||
            gun.Owner == soldier.SidearmItem || !_squads.LaneTargetOnFloor(uid, soldier) || _squads.Blinded(uid) ||
            !TryComp<HTNComponent>(uid, out var htn))
            return false;
        if (now < soldier.NextShot || !_gun.CanShoot(gun.Comp))
            return soldier.Search == ExpeditionSearch.Watch;

        var origin = _transform.GetMapCoordinates(uid);
        var lane = _transform.ToMapCoordinates(soldier.Lane);
        var offset = lane.Position - origin.Position;
        var distance = offset.Length();
        var vision = VisionRadius(uid, htn.Blackboard, out _, gun.Owner);
        var reach = Math.Max(vision, soldier.SuppressionRange);
        if (distance < soldier.RetreatRange || distance > reach ||
            _squads.ShouldWithdraw(uid, soldier) || _squads.SeekingRefuge(uid, soldier))
            return false;

        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(gun.Owner, ref ammo);
        if (ammo.Count <= 0)
            return false;

        var forward = offset / distance;
        var side = new Vector2(-forward.Y, forward.X);
        var width = soldier.LaneWidth * Math.Max(1, distance / Math.Max(vision, soldier.StepTolerance));
        var sweep = _random.NextFloat(-width, width);
        var edge = soldier.SearchDistance;
        ReadOnlySpan<Vector2> options = [side * sweep, Vector2.Zero, side * edge, -side * edge, -forward * edge];
        foreach (var shift in options)
        {
            var aim = offset + shift;
            var length = aim.Length();
            var point = new MapCoordinates(origin.Position + aim, origin.MapId);
            if (length < soldier.RetreatRange || length > reach ||
                !_examine.InRangeUnOccluded(origin, point, reach, null) ||
                BlockedShot(uid, soldier, default, origin.MapId, origin.Position, aim, length, firing: true))
                continue;

            if (!_rotate.TryFaceCoordinates(uid, point.Position))
                break;
            var previous = gun.Comp.LastFire;
            _gun.FireExpeditionLane(uid, gun, _transform.ToCoordinates(grid, point));
            if (previous == gun.Comp.LastFire)
                break;
            soldier.LaneRounds--;
            TrackBurst(soldier, gun.Comp);
            return true;
        }
        soldier.NextShot = now + soldier.LaneRetry;
        return false;
    }

    private void TrackBurst(ExpeditionSoldierComponent soldier, GunComponent gun, float distance = float.PositiveInfinity)
    {
        if (distance <= soldier.FullAutoRange && gun.SelectedMode == SelectiveFire.FullAuto)
        {
            soldier.Shots = 0;
            return;
        }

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
        Vector2 origin, Vector2 direction, float length, float spacing = 0, float traveled = 0)
    {
        foreach (var other in _lane)
        {
            if (other == uid || !_factionQuery.TryGetComponent(other, out var faction) ||
                !_factions.IsEntityFriendly(uid, (other, faction)) && !_factions.IsIgnored(uid, other))
                continue;

            var delta = _transform.GetWorldPosition(other) - origin;
            var distanceSquared = delta.LengthSquared();
            if (spacing > 0 && distanceSquared < spacing * spacing)
                return true;

            var along = Vector2.Dot(delta, direction);
            if (along < -soldier.LaneClearance)
                continue;
            if (distanceSquared > soldier.MuzzleClearance * soldier.MuzzleClearance)
            {
                if (along < 0 || along > length + Math.Max(soldier.LaneClearance, soldier.BeyondTarget))
                    continue;

                var clearance = soldier.LaneClearance + (traveled + along) * soldier.LaneSpread;
                if ((delta - direction * along).LengthSquared() > clearance * clearance)
                    continue;

                if (traveled == 0 && along > length + soldier.LaneClearance &&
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
