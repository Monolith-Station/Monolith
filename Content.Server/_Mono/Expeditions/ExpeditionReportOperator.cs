using System.Numerics;
using Content.Server.Doors.Systems;
using Content.Server.Interaction;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared.Doors.Components;
using Content.Shared.Interaction;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionReportOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField]
    public bool ReturnFromCover;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return ReturnFromCover || _entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier) &&
               (soldier.AlertUntil > _timing.CurTime || soldier.Covering?.Deadline > _timing.CurTime);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        if (!ReturnFromCover && soldier.Breach is { } breach)
            return _entities.System<ExpeditionSquadSystem>().ContinueBreach(uid, soldier, breach);

        var xform = _entities.GetComponent<TransformComponent>(uid);
        if (!ReturnFromCover && soldier.Covering is { } cover && cover.Deadline > _timing.CurTime &&
            soldier.AlertUntil == cover.SentryAlert && xform.MapID == cover.Watch.MapId && !_entities.HasComponent<ActorComponent>(uid))
        {
            if (soldier.Search != ExpeditionSearch.Watch)
                Watch(uid, soldier, cover.Watch.Position);
            return HTNOperatorStatus.Continuing;
        }

        if (soldier.AlertUntil <= _timing.CurTime)
            return HTNOperatorStatus.Finished;

        var contact = soldier.LastKnown;
        if (xform.GridUid is not { } grid || xform.MapID != contact.MapId || _entities.HasComponent<ActorComponent>(uid))
            return HTNOperatorStatus.Failed;

        var squads = _entities.System<ExpeditionSquadSystem>();
        if (!ReturnFromCover && soldier.HeardOnly && soldier.Search == ExpeditionSearch.None &&
            _timing.CurTime < soldier.IncomingUntil && soldier.Refuge == null)
        {
            var here = _entities.System<SharedTransformSystem>().GetWorldPosition(uid);
            var range = Vector2.Distance(here, contact.Position);
            if (range > soldier.StepTolerance)
                _entities.System<NPCCombatSystem>().Withdraw(uid, soldier, grid, here, contact, range);
        }
        if (!ReturnFromCover && soldier.Refuge is { } refuge)
        {
            if (!squads.SeekingRefuge(uid, soldier))
            {
                soldier.Refuge = null;
                _entities.System<NPCSteeringSystem>().Unregister(uid);
                soldier.Search = ExpeditionSearch.None;
            }
            else if (!_entities.TryGetComponent<NPCSteeringComponent>(uid, out var retreat))
            {
                var goal = _entities.System<SharedTransformSystem>().ToMapCoordinates(refuge);
                Move(uid, grid, soldier, goal, CanWalk(uid, goal));
                return HTNOperatorStatus.Continuing;
            }
            else if (retreat.Status == SteeringStatus.Moving)
                return HTNOperatorStatus.Continuing;
            else
                soldier.Refuge = null;
        }

        if (soldier.Disengaged(contact, _timing.CurTime))
        {
            if (ReturnFromCover)
                return HTNOperatorStatus.Finished;
            if (soldier.Search != ExpeditionSearch.Watch)
                Watch(uid, soldier, contact.Position);
            return HTNOperatorStatus.Continuing;
        }

        if (!ReturnFromCover && _timing.CurTime < soldier.AssaultUntil && _timing.CurTime >= soldier.CheckBreachAt &&
            _timing.CurTime >= soldier.HoldUntil && soldier.HeardDoor == null && soldier.ChargeItem.IsValid())
        {
            soldier.CheckBreachAt = _timing.CurTime + soldier.MoveInterval;
            if (squads.BeginBreach(uid, soldier, grid, null, assault: true))
                return HTNOperatorStatus.Continuing;
        }

        if (!ReturnFromCover && soldier.LaneRounds > 0 && _timing.CurTime < soldier.SuppressUntil &&
            _entities.System<NPCCombatSystem>().SuppressLane(uid, soldier, grid))
        {
            if (soldier.Search != ExpeditionSearch.Watch)
                Watch(uid, soldier, contact.Position);
            return HTNOperatorStatus.Continuing;
        }

        var underFire = _timing.CurTime < soldier.UnderFireUntil && soldier.ExposedAt is { } hit && hit.EntityId == grid;
        var watching = soldier.Search == ExpeditionSearch.Watch && soldier.HeardDoor == null;
        var ready = !ReturnFromCover && _timing.CurTime >= soldier.RecheckAt &&
            _timing.CurTime >= soldier.DefensiveUntil && _timing.CurTime >= soldier.HoldUntil;
        if (watching && (!ready || soldier.HeardOnly && !underFire))
            return HTNOperatorStatus.Continuing;
        if (watching || ready && underFire && soldier.HeardDoor == null && soldier.Search == ExpeditionSearch.None &&
            !squads.ShouldWithdraw(uid, soldier))
        {
            if (watching && squads.ShouldWithdraw(uid, soldier) || soldier.SearchSide != 0 || soldier.AnglesTried >= 2)
                return HTNOperatorStatus.Finished;
            soldier.AnglesTried++;
            soldier.RecheckAt = _timing.CurTime + soldier.MoveInterval;
            if (_entities.System<NPCCombatSystem>().FindSearchAngle(uid, soldier, grid, out var angle))
            {
                soldier.Search = ExpeditionSearch.Angle;
                Move(uid, grid, soldier, angle, true);
                return HTNOperatorStatus.Continuing;
            }
            if (watching && (!soldier.Pursue || soldier.HeardOnly))
                return HTNOperatorStatus.Finished;
            soldier.Search = ExpeditionSearch.None;
        }

        if (soldier.Search == ExpeditionSearch.None &&
            (_timing.CurTime < soldier.DefensiveUntil || squads.ShouldWithdraw(uid, soldier)))
        {
            if (ReturnFromCover)
                return HTNOperatorStatus.Finished;
            soldier.HeardDoor = null;
            Watch(uid, soldier, contact.Position);
            return HTNOperatorStatus.Continuing;
        }

        if (ReturnFromCover)
        {
            if (soldier.Search == ExpeditionSearch.Peek)
            {
                return _entities.TryGetComponent<NPCSteeringComponent>(uid, out var step) &&
                       step.Status == SteeringStatus.Moving && _timing.CurTime < step.LastStuckTime + soldier.MoveInterval
                    ? HTNOperatorStatus.Continuing
                    : HTNOperatorStatus.Finished;
            }

            if (soldier.FiringPosition is not { } peek ||
                !peek.InRange(_entities.System<SharedTransformSystem>().GetMapCoordinates(xform), soldier.ReloadStep + soldier.StepTolerance))
                return HTNOperatorStatus.Finished;

            var combat = _entities.System<NPCCombatSystem>();
            if (combat.ExposedPosition(soldier, grid, peek.Position) &&
                (soldier.HeardOnly || !combat.FindSearchAngle(uid, soldier, grid, out peek)))
                return HTNOperatorStatus.Finished;
            if (!CanWalk(uid, peek))
                return HTNOperatorStatus.Finished;

            soldier.Search = ExpeditionSearch.Peek;
            Move(uid, grid, soldier, peek, true);
            return HTNOperatorStatus.Continuing;
        }

        if (soldier.Search == ExpeditionSearch.None && _timing.CurTime >= soldier.HoldUntil &&
            soldier.GrenadeItem.IsValid() && soldier.Grenade is { CornerRadius: > 0 } grenade &&
            _timing.CurTime < soldier.GrenadeSeen + grenade.Exposure &&
            squads.CanThrow(uid, soldier, out var corner, preparing: true) && corner != null)
        {
            soldier.HoldUntil = soldier.GrenadeSeen + grenade.Exposure + grenade.ReadyTime;
            _entities.System<RotateToFaceSystem>().TryFaceCoordinates(uid, contact.Position);
        }

        if (_timing.CurTime < soldier.HoldUntil)
        {
            if (soldier.Search != ExpeditionSearch.None)
            {
                _entities.System<NPCSteeringSystem>().Unregister(uid);
                soldier.Search = ExpeditionSearch.None;
            }
            return HTNOperatorStatus.Continuing;
        }

        if (soldier.Search == ExpeditionSearch.None && soldier.HeardDoor == null && _timing.CurTime >= soldier.CheckDoorAt)
            soldier.HeardDoor = squads.FindEntry(uid, contact);

        if (soldier.HeardDoor is { } entry && _timing.CurTime >= soldier.CheckDoorAt)
        {
            soldier.CheckDoorAt = _timing.CurTime + soldier.LaneRetry;
            if (!_entities.TryGetComponent<DoorComponent>(entry, out var door) ||
                door.State == DoorState.Open)
            {
                soldier.HeardDoor = null;
                if (soldier.Search != ExpeditionSearch.Watch || soldier.Pursue)
                    soldier.Search = ExpeditionSearch.None;
            }
            else if (door.State == DoorState.Opening)
            {
                if (soldier.Search != ExpeditionSearch.Watch)
                    Watch(uid, soldier, contact.Position);
                return HTNOperatorStatus.Continuing;
            }
            else if (soldier.Search != ExpeditionSearch.Approach && squads.CoverEntry(uid, soldier, entry))
            {
                if (soldier.Search != ExpeditionSearch.Watch)
                    Watch(uid, soldier, contact.Position);
                soldier.CheckDoorAt = _timing.CurTime + soldier.CombatInterval;
                return HTNOperatorStatus.Continuing;
            }
            else if (door.State == DoorState.Closed && _entities.System<InteractionSystem>().InRangeUnobstructed(uid, entry))
            {
                if (_entities.System<DoorSystem>().HasAccess(entry, uid, door))
                    _entities.System<InteractionSystem>().InteractionActivate(uid, entry);
                if (door.State is not (DoorState.Opening or DoorState.Open))
                {
                    soldier.HeardDoor = null;
                    soldier.CheckDoorAt = _timing.CurTime + soldier.MoveInterval;
                }
                Watch(uid, soldier, contact.Position);
                return HTNOperatorStatus.Continuing;
            }
            else if (soldier.Search == ExpeditionSearch.Watch)
                soldier.Search = ExpeditionSearch.None;
        }

        if (soldier.Search == ExpeditionSearch.Watch)
            return HTNOperatorStatus.Continuing;

        if (soldier.Search == ExpeditionSearch.None)
        {
            var transform = _entities.System<SharedTransformSystem>();
            var origin = transform.GetWorldPosition(xform);
            if (soldier.HeardDoor is { } handle &&
                _entities.TryGetComponent<TransformComponent>(handle, out var doorTransform) && doorTransform.GridUid == grid)
            {
                var center = transform.GetWorldPosition(doorTransform);
                var approach = origin - center;
                if (approach.LengthSquared() > float.Epsilon && soldier.Senses is { } senses)
                {
                    var near = new MapCoordinates(center + Vector2.Normalize(approach) * senses.InvestigateBeyondDoor, contact.MapId);
                    soldier.Search = ExpeditionSearch.Approach;
                    Move(uid, grid, soldier, near, CanWalk(uid, near));
                    return HTNOperatorStatus.Continuing;
                }
            }

            var clear = CanWalk(uid, contact);
            if (!soldier.Pursue && clear && Vector2.DistanceSquared(origin, contact.Position) <= soldier.HoldRange * soldier.HoldRange)
                Watch(uid, soldier, contact.Position);
            else
            {
                soldier.Search = ExpeditionSearch.Approach;
                Move(uid, grid, soldier, contact, clear);
            }

            return HTNOperatorStatus.Continuing;
        }

        _entities.TryGetComponent<NPCSteeringComponent>(uid, out var steering);
        if (soldier.Assault != null && soldier.Search == ExpeditionSearch.Approach &&
            steering is { Status: SteeringStatus.Moving } && steering.Coordinates.EntityId == grid &&
            Vector2.DistanceSquared(xform.LocalPosition, steering.Coordinates.Position) <= soldier.RetreatRange * soldier.RetreatRange)
            ExpeditionWeaponOperator.Watch(_entities, uid, soldier);

        if (soldier.Search == ExpeditionSearch.Approach && soldier.ChargeItem.IsValid() &&
            (steering == null || steering.Status == SteeringStatus.NoPath ||
             steering is { Status: SteeringStatus.Moving, DirectMove: false, CurrentPath.Count: > 0 } &&
             _timing.CurTime >= soldier.RecheckAt))
        {
            soldier.RecheckAt = _timing.CurTime + soldier.MoveInterval;
            if (squads.BeginBreach(uid, soldier, grid, steering))
                return HTNOperatorStatus.Continuing;
        }
        if (steering == null || steering.Status == SteeringStatus.NoPath)
            Watch(uid, soldier, contact.Position);
        else if (steering.DirectMove && _timing.CurTime >= steering.LastStuckTime + soldier.MoveInterval)
            steering.DirectMove = false;
        else if (steering.Status == SteeringStatus.InRange)
        {
            var ahead = new MapCoordinates(contact.Position + soldier.LastDirection * soldier.SearchDistance, contact.MapId);
            if (soldier.Pursue && soldier.Search == ExpeditionSearch.Approach && soldier.LastDirection != Vector2.Zero && CanWalk(uid, ahead))
            {
                soldier.Search = ExpeditionSearch.CheckCorner;
                Move(uid, grid, soldier, ahead, true);
            }
            else
            {
                var look = soldier.Search == ExpeditionSearch.CheckCorner ? ahead.Position + soldier.LastDirection : contact.Position;
                Watch(uid, soldier, look);
            }
        }

        return HTNOperatorStatus.Continuing;
    }

    private bool CanWalk(EntityUid uid, MapCoordinates destination)
    {
        return _entities.System<InteractionSystem>().InRangeUnobstructed(uid, destination,
            InteractionSystem.MaxRaycastRange, CollisionGroup.MobMask);
    }

    private void Move(EntityUid uid, EntityUid grid, ExpeditionSoldierComponent soldier, MapCoordinates destination, bool direct)
    {
        var coordinates = _entities.System<SharedTransformSystem>().ToCoordinates(grid, destination);
        if (soldier.Assault != null)
        {
            if (soldier.Search == ExpeditionSearch.Approach && _timing.CurTime >= soldier.UnderFireUntil &&
                _timing.CurTime >= soldier.SuppressUntil)
            {
                var distance = Vector2.Distance(_entities.GetComponent<TransformComponent>(uid).LocalPosition, coordinates.Position);
                ExpeditionWeaponOperator.Lower(_entities, uid, soldier, distance - soldier.RetreatRange);
            }
            else if (soldier.Search is ExpeditionSearch.Peek or ExpeditionSearch.Angle or ExpeditionSearch.CheckCorner)
                ExpeditionWeaponOperator.Watch(_entities, uid, soldier);
        }
        var steering = _entities.System<NPCSteeringSystem>().Register(uid, coordinates);
        steering.DirectMove = direct;
        steering.ArriveOnLineOfSight = !soldier.Pursue && soldier.Refuge == null &&
            soldier.HeardDoor == null && soldier.Search is not (ExpeditionSearch.Peek or ExpeditionSearch.Angle);
        steering.Range = steering.ArriveOnLineOfSight ? soldier.RetreatRange : soldier.StepTolerance;
        steering.InRangeMaxSpeed = 0.03f;
        steering.Status = SteeringStatus.Moving;
    }

    private void Watch(EntityUid uid, ExpeditionSoldierComponent soldier, Vector2 position)
    {
        _entities.System<NPCSteeringSystem>().Unregister(uid);
        if (soldier.Assault != null)
            ExpeditionWeaponOperator.Watch(_entities, uid, soldier);
        _entities.System<RotateToFaceSystem>().TryFaceCoordinates(uid, position);
        soldier.RecheckAt = _timing.CurTime + soldier.MoveInterval + soldier.AimTime;
        soldier.Search = ExpeditionSearch.Watch;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _entities.System<NPCSteeringSystem>().Unregister(uid);
        if (!_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            return;

        if (soldier.Breach != null)
        {
            _entities.System<ExpeditionSquadSystem>().ReturnEquipment(uid, soldier, soldier.ChargeItem);
            soldier.Breach = null;
        }
        soldier.Search = ExpeditionSearch.None;
        soldier.AnglesTried = 0;
        soldier.SearchSide = 0;
        if (ReturnFromCover)
            soldier.FiringPosition = null;
        else
        {
            soldier.HeardDoor = null;
            soldier.CheckDoorAt = default;
            if (status != HTNOperatorStatus.BetterPlan)
            {
                soldier.ReportUntil = default;
                soldier.AlertUntil = default;
            }
        }
    }
}
