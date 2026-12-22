using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Examine;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCCombatSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private ExamineSystem _examine = default!;
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private MobStateSystem _mobs = default!;

    private HashSet<EntityUid> _lane = new();
    private EntityQuery<ExpeditionSoldierComponent> _soldiers;

    private bool ObserveExpeditionTarget(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 position, float distance)
    {
        if (HasComp<ActorComponent>(uid) || !TryComp<HTNComponent>(uid, out var htn) ||
            !_mobs.IsAlive(target) || (MetaData(target).Flags & MetaDataFlags.InContainer) != 0 ||
            _factions.IsEntityFriendly(uid, target))
            return false;

        var board = htn.Blackboard;
        var vision = board.GetValueOrDefault<float>(board.GetVisionRadiusKey(EntityManager), EntityManager);
        if (distance > vision || !_examine.InRangeUnOccluded(uid, target, vision))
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
            _squads.Callout(uid, soldier, ExpeditionCall.Contact, seen);
        }

        soldier.LastDirection = !acquired && offset.LengthSquared() > 0.01f ? Vector2.Normalize(offset) : Vector2.Zero;
        soldier.LastKnown = seen;
        soldier.AlertUntil = now + soldier.MemoryLifetime;
        if (now >= soldier.NextMove && (distance < soldier.RetreatRange || now >= soldier.HoldUntil &&
            (distance > soldier.HoldRange + soldier.StepTolerance || now < soldier.ReportUntil)))
            AdjustPosition(uid, soldier, xform, origin, distance, false, seen);

        return true;
    }

    private bool PrepareExpeditionShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 aim, float distance)
    {
        var now = _timing.CurTime;
        if (now < soldier.NextShot || soldier.Contact != target || HasComp<ActorComponent>(uid))
            return false;

        if (!_examine.InRangeUnOccluded(uid, target, distance + 0.1f) || _factions.IsEntityFriendly(uid, target) ||
            (MetaData(target).Flags & MetaDataFlags.InContainer) != 0)
        {
            soldier.NextShot = now + soldier.LaneRetry;
            return false;
        }

        var direction = aim - origin;
        var length = direction.Length();
        if (length < float.Epsilon)
            return false;

        var margin = soldier.LaneClearance + length * soldier.LaneSpread;
        _lane.Clear();
        _lookup.GetEntitiesIntersecting(xform.MapID, Box2.FromTwoPoints(origin, aim).Enlarged(margin), _lane,
            LookupFlags.Dynamic | LookupFlags.Approximate);
        if (!FriendlyInLane(uid, soldier, origin, direction / length, length))
            return true;

        if (now >= soldier.NextMove)
            AdjustPosition(uid, soldier, xform, origin, distance, true, _transform.GetMapCoordinates(target));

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
        Vector2 origin, Vector2 direction, float length)
    {
        foreach (var other in _lane)
        {
            if (other == uid || !_factionQuery.TryGetComponent(other, out var faction) ||
                !_factions.IsEntityFriendly(uid, (other, faction)))
                continue;

            var delta = _transform.GetWorldPosition(other) - origin;
            var along = Vector2.Dot(delta, direction);
            if (along < 0 || along > length + soldier.LaneClearance)
                continue;

            var clearance = soldier.LaneClearance + along * soldier.LaneSpread;
            if ((delta - direction * along).LengthSquared() <= clearance * clearance)
                return true;
        }

        return false;
    }

    private void AdjustPosition(EntityUid uid, ExpeditionSoldierComponent soldier, TransformComponent xform,
        Vector2 origin, float distance, bool blocked, MapCoordinates contact)
    {
        var now = _timing.CurTime;
        if (xform.GridUid is not { } grid || distance <= float.Epsilon)
            return;

        if (_steeringQuery.TryGetComponent(uid, out var active) && active.Status == SteeringStatus.Moving &&
            now < active.LastStuckTime + soldier.MoveInterval && !blocked && distance >= soldier.RetreatRange)
            return;

        soldier.NextMove = now + soldier.CombatInterval;
        var direction = (contact.Position - origin) / distance;
        var lateral = new Vector2(-direction.Y, direction.X);
        var flank = now < soldier.ReportUntil && soldier.Report.MapId == xform.MapID &&
            distance >= soldier.RetreatRange && distance <= soldier.HoldRange + soldier.StepTolerance &&
            Vector2.DistanceSquared(soldier.Report.Position, contact.Position) <= soldier.StepDistance * soldier.StepDistance &&
            Vector2.Dot(soldier.Observer.Position - contact.Position, direction) < 0;
        if (flank ? Vector2.Dot(soldier.Observer.Position - origin, lateral) > 0 : soldier.ApproachBias < 0)
            lateral = -lateral;

        var step = flank || blocked ? Math.Min(distance, soldier.FlankDistance) : soldier.StepDistance;
        var diagonal = blocked && !flank && distance > soldier.RetreatRange + soldier.StepDistance;
        var advance = Math.Clamp(distance - soldier.HoldRange, -step, step);
        if (!flank && !blocked && distance >= soldier.RetreatRange && distance <= soldier.HoldRange + soldier.StepTolerance)
            return;

        var candidates = diagonal ? 4 : 2;
        for (var i = 0; i < candidates; i++)
        {
            var side = i % 2 == 0 ? lateral : -lateral;
            var offset = flank || blocked ? side * step : direction * advance;
            if (diagonal && i < 2)
                offset = Vector2.Normalize(side + direction) * step;
            else if (flank)
            {
                var inward = step * step / (2 * distance);
                offset = offset * MathF.Sqrt(1 - inward * inward / (step * step)) + direction * inward;
            }

            else if (!blocked && i == 0 && advance > 0)
                offset += lateral * (advance * MathF.Abs(soldier.ApproachBias));

            if (now < soldier.ReconsiderAt && Vector2.Dot(soldier.LastStep, offset) < 0 && distance >= soldier.RetreatRange)
                continue;

            var destination = new MapCoordinates(origin + offset, xform.MapID);
            var shot = contact.Position - destination.Position;
            var range = shot.Length();
            if (range <= float.Epsilon || (blocked && FriendlyInLane(uid, soldier, destination.Position, shot / range, range)) ||
                !_interaction.InRangeUnobstructed(uid, destination, offset.Length() + 0.1f, CollisionGroup.MobMask) ||
                !_interaction.InRangeUnobstructed(destination, contact, distance + step + 0.1f,
                    CollisionGroup.Impassable | CollisionGroup.InteractImpassable) ||
                !_examine.InRangeUnOccluded(destination, contact, distance + step + 0.1f, null))
                continue;

            CommitStep(uid, soldier, grid, destination, offset);
            if (flank)
            {
                soldier.ReportUntil = default;
                _squads.Callout(uid, soldier, ExpeditionCall.Flank);
            }
            else if (!blocked && distance > soldier.HoldRange)
                _squads.Callout(uid, soldier, ExpeditionCall.Advance);
            break;
        }
    }

    public void StepDuringReload(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        var xform = Transform(uid);
        if (xform.GridUid is not { } grid || soldier.AlertUntil <= _timing.CurTime ||
            soldier.LastKnown.MapId != xform.MapID || soldier.ReloadStep <= soldier.StepTolerance)
            return;

        var origin = _transform.GetWorldPosition(xform);
        var aim = soldier.LastKnown.Position - origin;
        if (aim.LengthSquared() <= float.Epsilon)
            return;

        var side = Vector2.Normalize(new Vector2(-aim.Y, aim.X)) * soldier.ReloadStep;
        if (soldier.ApproachBias < 0)
            side = -side;
        for (var i = 0; i < 2; i++, side = -side)
        {
            var destination = new MapCoordinates(origin + side, xform.MapID);
            if (!_interaction.InRangeUnobstructed(uid, destination, soldier.ReloadStep + 0.1f, CollisionGroup.MobMask))
                continue;

            CommitStep(uid, soldier, grid, destination, side);
            break;
        }
    }

    private void CommitStep(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid, MapCoordinates destination, Vector2 offset)
    {
        soldier.LastStep = offset;
        soldier.ReconsiderAt = _timing.CurTime + soldier.MoveInterval;
        var steering = _steering.Register(uid, _transform.ToCoordinates(grid, destination));
        steering.DirectMove = true;
        steering.ArriveOnLineOfSight = false;
        steering.Range = soldier.StepTolerance;
        steering.InRangeMaxSpeed = null;
        steering.Status = SteeringStatus.Moving;
    }
}
