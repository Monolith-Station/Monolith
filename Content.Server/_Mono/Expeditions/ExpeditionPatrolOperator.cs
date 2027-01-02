using System.Numerics;
using Content.Server.Interaction;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.NPC;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

internal sealed class ExpeditionPatrol(EntityUid grid, List<Vector2i> route, int start, int direction)
{
    public EntityUid Grid = grid;
    public int Index = start;
    public int Order;
    public TimeSpan HoldUntil;
    public bool Watching;
    public TimeSpan NextCheck;
    public TimeSpan LastPassCheck;
    public TimeSpan LegDeadline;
    public TimeSpan RegroupUntil;
    public int LeadIndex;
    public EntityUid Leader;
    public ExpeditionRoam? Roam;
    public List<EntityCoordinates>? Posts;
    private EntityCoordinates _danger;
    private TimeSpan _avoidUntil;
    private float _radius;

    public bool Avoids(Vector2 origin, Vector2 point, TimeSpan now)
    {
        if (now >= _avoidUntil || _danger.EntityId != Grid)
            return false;
        var step = point - origin;
        var toward = Vector2.Dot(_danger.Position - origin, step);
        if (toward <= 0)
            return false;
        var nearest = origin + step * Math.Min(1f, toward / step.LengthSquared());
        return Vector2.DistanceSquared(_danger.Position, nearest) < _radius * _radius;
    }

    public void Disengage(EntityCoordinates danger, TimeSpan now, ExpeditionSoldierComponent soldier)
    {
        if (danger.EntityId != Grid)
            return;
        if (now >= _avoidUntil || _danger.EntityId != Grid)
        {
            if (Roam != null)
                Roam.Transfer = null;
            Advance(now + soldier.ManeuverInterval, true, true);
        }
        _danger = danger;
        _radius = soldier.WithdrawRange;
        _avoidUntil = now + soldier.MemoryLifetime + soldier.ManeuverInterval;
    }

    public EntityCoordinates Destination(int rank, int count, float spacing)
    {
        if (Posts is { Count: > 0 })
            return Posts[rank % Posts.Count];
        if (Roam != null)
            return new EntityCoordinates(Grid, Roam.Position(rank, count, spacing));

        var position = (Vector2) route[Index] + new Vector2(0.5f);
        if (rank == 0)
            return new EntityCoordinates(Grid, position);

        var previous = (Index - direction + route.Count) % route.Count;
        var offset = (Vector2) (route[previous] - route[Index]);
        var length = offset.Length();
        var behind = rank * Math.Min(spacing, length / count);
        return new EntityCoordinates(Grid, length > 0 ? position + offset * (behind / length) : position);
    }

    public bool StraightAhead()
    {
        if (Roam != null || route.Count < 3)
            return false;

        var incoming = route[Index] - route[(Index - direction + route.Count) % route.Count];
        var outgoing = route[(Index + direction + route.Count) % route.Count] - route[Index];
        return incoming.X * outgoing.Y == incoming.Y * outgoing.X &&
               incoming.X * outgoing.X + incoming.Y * outgoing.Y > 0;
    }

    public void Relieve(EntityUid member, int replacement)
    {
        if (member != Leader || RegroupUntil != default)
            return;

        Leader = default;
        LeadIndex = replacement;
        Order++;
    }

    public void Advance(TimeSpan resume, bool reverse, bool watch = false)
    {
        Leader = default;
        Watching = watch;
        if (Roam != null)
        {
            if (reverse && Roam.Ready)
                LeadIndex++;
            Roam.Clear(reverse);
        }
        else
        {
            if (reverse)
                direction = -direction;
            Index = (Index + direction + route.Count) % route.Count;
        }
        Order++;
        LegDeadline = default;
        RegroupUntil = default;
        HoldUntil = resume;
    }
}

public sealed partial class ExpeditionPatrolOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;

    [DataField(required: true)]
    public float Spacing;

    [DataField(required: true)]
    public float Tolerance;

    [DataField(required: true)]
    public TimeSpan CheckInterval;

    [DataField(required: true)]
    public TimeSpan LegTimeout;

    [DataField(required: true)]
    public TimeSpan RetryDelay;

    [DataField(required: true)]
    public int WatchEvery;

    [DataField(required: true)]
    public TimeSpan WatchTime;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier) &&
               soldier.Squad?.Patrol is { } patrol &&
               _entities.GetComponent<TransformComponent>(uid).ParentUid == patrol.Grid;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        var squad = soldier.Squad;
        var transform = _entities.GetComponent<TransformComponent>(uid);
        if (squad?.Patrol is not { } patrol || transform.ParentUid != patrol.Grid)
            return HTNOperatorStatus.Failed;

        var now = _timing.CurTime;
        if (now < patrol.HoldUntil || patrol.Roam is { Ready: false })
        {
            if (soldier.PatrolOrder != -1)
            {
                Stop(uid, soldier);
                if (patrol.Watching && now < patrol.HoldUntil)
                    ExpeditionWeaponOperator.Watch(_entities, uid, soldier);
            }
            if (patrol.Roam is { } roam && now >= patrol.HoldUntil && now >= patrol.NextCheck)
            {
                patrol.NextCheck = now + CheckInterval;
                for (var i = 0; i < squad.Members.Count; i++)
                {
                    var index = (patrol.LeadIndex + i) % squad.Members.Count;
                    var leader = squad.Members[index];
                    if (!_entities.HasComponent<ActiveNPCComponent>(leader) ||
                        !_entities.TryGetComponent<TransformComponent>(leader, out var leaderTransform) || leaderTransform.ParentUid != patrol.Grid ||
                        leader != uid && (!_entities.TryGetComponent<ExpeditionSoldierComponent>(leader, out var candidate) ||
                            candidate.Crossing || now < candidate.AlertUntil || now < candidate.UnderFireUntil))
                        continue;
                    patrol.LeadIndex = index;
                    if (_entities.System<ExpeditionSquadSystem>().TryRoamStairs(leader, leaderTransform, patrol, roam, now))
                        return HTNOperatorStatus.Finished;
                    _entities.TryGetComponent<ExpeditionRoadsComponent>(patrol.Grid, out var roads);
                    roam.Select(leader, leaderTransform.LocalPosition, patrol, _entities.System<PathfindingSystem>(), _random, RetryDelay, roads, Tolerance);
                    break;
                }
            }
            return HTNOperatorStatus.Continuing;
        }

        if (patrol.Roam != null)
        {
            if (patrol.LegDeadline == default)
                patrol.LegDeadline = now + LegTimeout;
            else if (now >= patrol.LegDeadline || patrol.RegroupUntil != default && now >= patrol.RegroupUntil)
            {
                patrol.Advance(now, patrol.RegroupUntil == default);
                return HTNOperatorStatus.Continuing;
            }
            if (soldier.PatrolOrder == patrol.Order && now < soldier.RetryPatrolAt)
                return HTNOperatorStatus.Continuing;
        }

        var watch = WatchEvery > 0 && (patrol.Order + 1) % WatchEvery == 0;
        if (!watch && patrol.Order > 0 && soldier.PatrolOrder == patrol.Order && patrol.LastPassCheck != now &&
            patrol.StraightAhead())
        {
            patrol.LastPassCheck = now;
            if (Together(squad, patrol, passing: true))
                patrol.Advance(now, false);
        }

        if (soldier.Assault == null && soldier.PatrolOrder == -1 && _entities.System<GunSystem>().TryGetGun(uid, out var gun))
            ExpeditionWeaponOperator.Stow(_entities, uid, soldier, gun);

        if (_entities.TryGetComponent<ExpeditionScavengerComponent>(uid, out var scavenger) && now >= scavenger.NextSearch)
            _entities.System<ExpeditionSquadSystem>().Scavenge(uid, soldier, scavenger);

        if (soldier.PatrolOrder != patrol.Order || !_entities.TryGetComponent<NPCSteeringComponent>(uid, out var steering))
        {
            var rank = 0;
            var count = 0;
            for (var i = 0; i < squad.Members.Count; i++)
            {
                var member = squad.Members[(patrol.LeadIndex + i) % squad.Members.Count];
                if (!_entities.HasComponent<ActiveNPCComponent>(member) ||
                    _entities.GetComponent<TransformComponent>(member).ParentUid != patrol.Grid)
                    continue;
                if (member == uid)
                    rank = count;
                count++;
            }
            if (rank == 0 && patrol.Roam != null)
                patrol.Leader = uid;
            var destination = patrol.Destination(rank, Math.Max(1, count), Spacing);
            if (patrol.Avoids(transform.LocalPosition, destination.Position, now))
            {
                Stop(uid, soldier);
                patrol.Advance(now + RetryDelay, true);
                return HTNOperatorStatus.Continuing;
            }
            if (soldier.Assault != null && now >= soldier.AlertUntil && now >= soldier.UnderFireUntil)
            {
                var distance = Vector2.Distance(transform.LocalPosition, destination.Position);
                ExpeditionWeaponOperator.Lower(_entities, uid, soldier, distance - Tolerance);
            }
            steering = _entities.System<NPCSteeringSystem>().Register(uid, destination);
            steering.DirectMove = patrol.Roam == null && _entities.System<InteractionSystem>().InRangeUnobstructed(uid,
                destination, InteractionSystem.MaxRaycastRange, CollisionGroup.MobMask);
            steering.Status = SteeringStatus.Moving;
            steering.ArriveOnLineOfSight = false;
            steering.InRangeMaxSpeed = 0.03f;
            steering.Range = Tolerance;
            soldier.RetryPatrolAt = default;
            soldier.PatrolDeadline = now + LegTimeout;
            soldier.PatrolOrder = patrol.Order;
            return HTNOperatorStatus.Continuing;
        }

        if (steering.Status == SteeringStatus.InRange)
        {
            if (patrol.Posts != null)
                return HTNOperatorStatus.Continuing;
            if (patrol.Roam is { } route && patrol.RegroupUntil == default &&
                Vector2.DistanceSquared(transform.LocalPosition, route.End) <= Tolerance * Tolerance)
                patrol.RegroupUntil = now + soldier.MoveInterval;
            if (now >= patrol.NextCheck)
            {
                if (watch && soldier.Assault != null)
                    ExpeditionWeaponOperator.Watch(_entities, uid, soldier);
                patrol.NextCheck = now + CheckInterval;
                if (Together(squad, patrol))
                {
                    patrol.Advance(watch ? now + WatchTime : now, false, watch);
                }
            }
        }
        else if (steering.Status == SteeringStatus.NoPath || now >= soldier.PatrolDeadline)
        {
            if (patrol.Roam is { } route && steering.Coordinates.Position != route.End)
            {
                _entities.System<NPCSteeringSystem>().Unregister(uid, steering);
                soldier.RetryPatrolAt = now + RetryDelay;
                return HTNOperatorStatus.Continuing;
            }
            Stop(uid, soldier);
            patrol.Advance(now + RetryDelay, true);
        }
        else if (steering.DirectMove && now >= steering.LastStuckTime + soldier.MoveInterval)
            steering.DirectMove = false;

        return HTNOperatorStatus.Continuing;
    }

    private bool Together(ExpeditionSquad squad, ExpeditionPatrol patrol, bool passing = false)
    {
        foreach (var member in squad.Members)
        {
            if (!_entities.HasComponent<ActiveNPCComponent>(member) ||
                !_entities.TryGetComponent<ExpeditionSoldierComponent>(member, out var other) ||
                other.Squad != squad || !_entities.TryGetComponent<TransformComponent>(member, out var transform) ||
                transform.ParentUid != patrol.Grid)
                continue;

            if (other.PatrolOrder != patrol.Order ||
                !_entities.TryGetComponent<NPCSteeringComponent>(member, out var steering))
                return false;

            if (passing)
            {
                if (!steering.DirectMove || steering.Status == SteeringStatus.NoPath ||
                    steering.Coordinates.EntityId != patrol.Grid ||
                    Vector2.DistanceSquared(transform.LocalPosition, steering.Coordinates.Position) > Tolerance * Tolerance)
                    return false;
            }
            else if (steering.Status != SteeringStatus.InRange)
                return false;
        }

        return true;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            return;

        if (soldier.Squad is { Patrol: { Roam: { Ready: true } } patrol } squad && patrol.Leader == uid &&
            soldier.PatrolOrder == patrol.Order)
        {
            for (var i = 1; i < squad.Members.Count; i++)
            {
                var index = (patrol.LeadIndex + i) % squad.Members.Count;
                var next = squad.Members[index];
                if (next == uid || !_entities.HasComponent<ActiveNPCComponent>(next) ||
                    !_entities.TryGetComponent<ExpeditionSoldierComponent>(next, out var other) || other.Crossing ||
                    other.PatrolOrder != patrol.Order && (_timing.CurTime < other.AlertUntil || _timing.CurTime < other.UnderFireUntil) ||
                    !_entities.TryGetComponent<TransformComponent>(next, out var transform) || transform.ParentUid != patrol.Grid)
                    continue;
                patrol.Relieve(uid, index);
                break;
            }
        }
        Stop(uid, soldier);
    }

    private void Stop(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        soldier.PatrolOrder = -1;
        _entities.System<NPCSteeringSystem>().Unregister(uid);
    }
}
