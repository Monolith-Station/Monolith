using System.Numerics;
using System.Threading;
using Content.Server._CE.ZLevels.LaddersCache;
using Content.Server.Interaction;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Movement.Systems;
using Content.Shared.NPC;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

internal record struct ExpeditionStair(EntityUid From, EntityUid To, EntityUid Ramp, Vector2i Tile, Vector2i Step)
{
    public Vector2 Entrance => Tile - Step + new Vector2(0.5f);
    public Vector2 Exit => Tile + Step + new Vector2(0.5f);
    public ExpeditionStair Reverse() => new(To, From, Ramp, Tile, -Step);

    public bool SameLaneGroup(ExpeditionStair other) => From == other.From && To == other.To && Step == other.Step &&
        (Tile == other.Tile || Tile - other.Tile == new Vector2i(-Step.Y, Step.X) || Tile - other.Tile == new Vector2i(Step.Y, -Step.X));
}

public sealed partial class ExpeditionStairOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField]
    public bool Crossing;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier) &&
               (Crossing ? soldier.Crossing : Route(soldier, _entities.GetComponent<TransformComponent>(uid).ParentUid, _timing.CurTime) != null);
    }

    internal static ExpeditionStair? Route(ExpeditionSoldierComponent soldier, EntityUid from, TimeSpan now)
    {
        if (now < soldier.RetryStairsAt || now < soldier.HoldUntil || soldier.Covering?.Deadline > now)
            return null;
        if (now < soldier.AlertUntil)
            return now >= soldier.DefensiveUntil ? soldier.Pursuit : null;
        if (soldier.ReturnStairs is { Count: > 0 } trail)
            return trail.Peek();
        return now < soldier.DefensiveUntil || now < soldier.DisengagedUntil || soldier.StairTimeout <= TimeSpan.Zero
            ? null
            : soldier.Squad?.Patrol?.Roam?.Route(from, now);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        var status = _entities.System<ExpeditionSquadSystem>().UseStairs(uid, soldier);
        if (status == HTNOperatorStatus.Failed)
            soldier.StairDeadline = default;
        return status;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            return;

        if (soldier.Crossing)
        {
            if (!_entities.HasComponent<ActorComponent>(uid) && _entities.TryGetComponent<InputMoverComponent>(uid, out var mover))
            {
                mover.CurTickWalkMovement = mover.CurTickSprintMovement = Vector2.Zero;
                var ev = new SpriteMoveEvent(false);
                _entities.EventBus.RaiseLocalEvent(uid, ref ev);
            }
            if (status != HTNOperatorStatus.Finished && soldier.StairDeadline > _timing.CurTime)
                return;
            soldier.Crossing = false;
        }
        else
            _entities.System<NPCSteeringSystem>().Unregister(uid);

        if (status == HTNOperatorStatus.Failed && soldier.Approach is { } failed)
        {
            soldier.FailedRamp = failed.Ramp;
            _entities.System<ExpeditionSquadSystem>().FailedTransfer(uid, soldier, failed);
        }
        soldier.Approach = null;
        if (status == HTNOperatorStatus.Failed)
        {
            soldier.Pursuit = null;
            soldier.RetryStairsAt = _timing.CurTime + soldier.StairRetry;
            if (soldier.Squad?.Patrol?.Roam != null && soldier.ReturnStairs is not { Count: > 0 } &&
                _timing.CurTime >= soldier.AlertUntil)
                soldier.RetryStairsAt += soldier.MoveInterval;
        }
    }
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private SharedMoverController _mover = default!;

    private void InitializeStairs()
    {
        SubscribeLocalEvent<MobStateComponent, CEZLevelMapMoveEvent>(OnFloorChange);
    }

    internal static void LoseContact(ExpeditionSoldierComponent soldier)
    {
        soldier.Contact = default;
        soldier.LaneTarget = default;
        soldier.LaneRounds = 0;
        soldier.SuppressUntil = default;
        soldier.GrenadeContact = default;
        soldier.GrenadeSeen = default;
        soldier.CornerLanding = null;
        soldier.AssaultUntil = default;
    }

    internal bool LaneTargetOnFloor(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        return Exists(soldier.LaneTarget) && Transform(soldier.LaneTarget).MapID == Transform(uid).MapID;
    }

    private void OnFloorChange(Entity<MobStateComponent> mover, ref CEZLevelMapMoveEvent args)
    {
        if (Count<ExpeditionSoldierComponent>() == 0)
            return;

        var xform = Transform(mover);
        var stair = GetStair(xform, args.Offset);
        if (TryComp<ExpeditionSoldierComponent>(mover, out var soldier))
        {
            LoseContact(soldier);
            soldier.FailedRamp = default;
            var pursuing = soldier.Crossing && soldier.Pursuit != null && soldier.Pursuit == stair;
            soldier.Pursuit = null;
            soldier.AlertUntil = default;
            soldier.LastKnown = default;
            soldier.LastDirection = Vector2.Zero;
            soldier.FocusTarget = default;
            soldier.LastEnemy = default;
            soldier.Threats.Clear();
            soldier.ReportUntil = default;
            soldier.IncomingUntil = default;
            soldier.HeardDoor = null;
            soldier.Refuge = null;
            soldier.Covering = null;
            soldier.FiringPosition = null;
            soldier.Search = ExpeditionSearch.None;
            if (stair is { } used && soldier.StairTimeout > TimeSpan.Zero && !ClaimedRecruit(mover))
            {
                if (pursuing)
                {
                    soldier.LastKnown = new MapCoordinates(used.Exit, xform.MapID);
                    soldier.LastDirection = used.Step;
                    soldier.AlertUntil = _timing.CurTime + soldier.ReportLifetime;
                }
                soldier.StairAwakeUntil = _timing.CurTime + soldier.MemoryLifetime + soldier.StairTimeout + soldier.StairRetry;
                if (!pursuing && soldier.Squad?.Patrol is { Roam: { } roam } patrol &&
                    JoinsPatrol(mover, soldier, soldier.Squad, patrol, roam, used))
                {
                    soldier.ReturnStairs?.Clear();
                    var now = _timing.CurTime;
                    if (patrol.Grid == used.From)
                    {
                        patrol.Grid = used.To;
                        patrol.Advance(now + soldier.MoveInterval, true);
                        roam.Crossed(used, now);
                        foreach (var member in soldier.Squad.Members)
                        {
                            if (TryComp<ExpeditionSoldierComponent>(member, out var ally) && ally.ReturnStairs is { Count: > 0 } &&
                                TryComp(member, out TransformComponent? other) && other.ParentUid == used.To)
                                ally.ReturnStairs.Clear();
                        }
                    }
                    if (!soldier.Crossing && OpenStair(mover, soldier, used))
                    {
                        soldier.Approach = used;
                        soldier.Crossing = true;
                        soldier.StairDeadline = now + soldier.StairTimeout;
                    }
                }
                else
                {
                    var trail = soldier.ReturnStairs ??= new();
                    if (trail.TryPeek(out var back) && back.To == used.To)
                        trail.Pop();
                    else
                        trail.Push(used.Reverse());
                }
            }
            else
                soldier.ReturnStairs?.Clear();
        }

        var query = EntityQueryEnumerator<ActiveNPCComponent, ExpeditionSoldierComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var observer, out var eye))
        {
            var witnessed = observer.Contact == mover.Owner;
            if ((!witnessed && (observer.Contact.IsValid() || observer.LaneTarget != mover.Owner)) ||
                eye.MapID == xform.MapID || HasComp<ActorComponent>(uid))
                continue;

            LoseContact(observer);
            var now = _timing.CurTime;
            if (!witnessed || stair is not { } link || eye.ParentUid != link.From ||
                !(observer.PursueStairs ?? observer.Pursue) || observer.StairTimeout <= TimeSpan.Zero ||
                now >= observer.AlertUntil || observer.Disengaged(observer.LastKnown, now) || Blinded(uid) ||
                (now - observer.LastSample).TotalSeconds > 2 * NPCCombatSystem.UnoccludedCooldown ||
                !observer.LastKnown.InRange(new MapCoordinates(link.Entrance, eye.MapID), observer.SearchDistance) ||
                !TryComp<CEZPhysicsComponent>(uid, out var body) || !body.AutoStep || ShouldWithdraw(uid, observer))
                continue;

            observer.Pursuit = link;
            observer.StairAwakeUntil = now + observer.StairTimeout;
        }
    }

    private bool JoinsPatrol(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionSquad squad,
        ExpeditionPatrol patrol, ExpeditionRoam roam, ExpeditionStair used)
    {
        if (!HasComp<ActiveNPCComponent>(uid) || !_mobs.IsAlive(uid))
            return false;
        if (roam.TransitRamps && patrol.Grid == used.To)
            return true;
        if (soldier.Crossing && soldier.Approach is { } approach && approach.SameLaneGroup(used) &&
            soldier.ReturnStairs is not { Count: > 0 } && roam.Route(used.From, _timing.CurTime) is { } route &&
            route.SameLaneGroup(approach))
            return true;
        return roam.TransitRamps && patrol.Grid == used.From && !HasSquadOnFloor(squad, used.From);
    }

    internal void FailedTransfer(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionStair failed)
    {
        if (soldier.Squad is not { Patrol.Roam: { TransitRamps: true, Transfer: { } route } roam } squad ||
            !route.SameLaneGroup(failed) || soldier.Pursuit != null || soldier.ReturnStairs is { Count: > 0 })
            return;

        var now = _timing.CurTime;
        foreach (var member in squad.Members)
        {
            if (member == uid || !HasComp<ActiveNPCComponent>(member) || !_mobs.IsAlive(member) ||
                !TryComp(member, out TransformComponent? xform) || xform.ParentUid != route.From ||
                !TryComp<ExpeditionSoldierComponent>(member, out var ally) || now < ally.AlertUntil)
                continue;
            if (ally.Approach is { } approach && route.SameLaneGroup(approach) && now < ally.StairDeadline)
                return;
        }
        roam.Reject(route, now, soldier.StairRetry);
    }

    private bool HasSquadOnFloor(ExpeditionSquad squad, EntityUid floor)
    {
        foreach (var member in squad.Members)
        {
            if (TryComp(member, out TransformComponent? transform) && transform.ParentUid == floor && _mobs.IsAlive(member))
                return true;
        }
        return false;
    }

    private HashSet<Entity<CEZLevelHighGroundComponent>> _ramps = new();

    internal bool TryRoamStairs(EntityUid leader, TransformComponent eye, ExpeditionPatrol patrol, ExpeditionRoam roam, TimeSpan now)
    {
        if (roam.Transfer is { } current && current.From == patrol.Grid && now < roam.TransferUntil)
            return true;
        var onMission = roam.TransitRamps && roam.ObjectiveFloor != null;
        var travelling = onMission && !roam.InBounds(eye.LocalPosition);
        if (roam.Pending || roam.Return != null || now < roam.CheckStairsAt || roam.StairInterval <= TimeSpan.Zero ||
            !travelling && roam.ObjectiveFloor != null && (roam.ObjectiveFloor == patrol.Grid || !roam.InBounds(eye.LocalPosition)) ||
            !TryComp<ExpeditionSoldierComponent>(leader, out var soldier) || ClaimedRecruit(leader) ||
            now < soldier.AlertUntil || now < soldier.DefensiveUntil || now < soldier.DisengagedUntil ||
            soldier.StairTimeout <= TimeSpan.Zero || eye.MapUid != patrol.Grid || !HasComp<CEZMapComponent>(patrol.Grid))
            return false;

        var first = roam.CheckStairsAt == default;
        roam.CheckStairsAt = now + (onMission ? soldier.MoveInterval : roam.StairInterval);
        if (first && !onMission || !_random.Prob(roam.StairChance))
            return false;

        var origin = eye.LocalPosition;
        if (onMission && roam.Departure is { } departure && departure.From == patrol.Grid &&
            !HasComp<VehicleRampComponent>(departure.Ramp) && !roam.Rejected(departure.Ramp, now) &&
            !patrol.Avoids(origin, departure.Entrance, now) && OpenStair(leader, soldier, departure))
        {
            PlanTransfer(leader, soldier, patrol, roam, departure, eye.Coordinates, false);
            return true;
        }

        var checkLanding = onMission && !travelling;
        var center = checkLanding ? roam.Home : origin;
        var range = checkLanding ? roam.ObjectiveStairRange : roam.StairRange;
        var best = float.PositiveInfinity;
        ExpeditionStair? choice = null;
        for (var offset = -1; offset <= 1; offset += 2)
        {
            if (!_levels.TryMapOffset(patrol.Grid, offset, out var other) ||
                !travelling && roam.ObjectiveFloor is { } floor && other.Owner != floor)
                continue;
            if (!roam.TransitRamps && offset > 0 && !HasComp<RoofComponent>(other.Owner))
                continue;
            var lower = offset > 0 ? patrol.Grid : other.Owner;
            _ramps.Clear();
            _lookup.GetEntitiesInRange(new EntityCoordinates(lower, center), range, _ramps, LookupFlags.Static | LookupFlags.Approximate);
            foreach (var (uid, slope) in _ramps)
            {
                if (!slope.Stick || slope.Corner || slope.HeightCurve is not [>= 1, .., < 1])
                    continue;
                var ramp = Transform(uid);
                if (ramp.ParentUid != lower || !ramp.Anchored)
                    continue;
                var step = -ramp.LocalRotation.GetCardinalDir().ToIntVec() * offset;
                var stair = new ExpeditionStair(patrol.Grid, other.Owner, uid, ramp.LocalPosition.Floored(), step);
                var distance = Vector2.Distance(origin, stair.Entrance);
                var score = distance + (roam.LastRamp == uid ? range : 0);
                if (travelling)
                {
                    if (!HasComp<VehicleRampComponent>(uid) || Vector2.Dot(stair.Step, roam.Home - stair.Entrance) <= 0 ||
                        Vector2.DistanceSquared(stair.Exit, roam.Home) >= Vector2.DistanceSquared(origin, roam.Home))
                        continue;
                    score += Vector2.Distance(stair.Exit, roam.Home);
                }
                if (Vector2.DistanceSquared(center, stair.Entrance) > range * range || score >= best ||
                    !checkLanding && roam.Backtracks(stair) || !onMission && !roam.InBounds(stair.Exit) || roam.Rejected(uid, now) ||
                    patrol.Avoids(origin, stair.Entrance, now) ||
                    !roam.TransitRamps && offset > 0 && (!TryComp<RoofComponent>(other.Owner, out var roof) || !SharedRoofSystem.HasRoofFlag(roof, stair.Tile + step)) ||
                    !OpenStair(leader, soldier, stair))
                    continue;
                choice = stair;
                best = score;
            }
        }
        _ramps.Clear();
        if (choice is not { } route)
            return false;

        if (onMission)
            PlanTransfer(leader, soldier, patrol, roam, route, eye.Coordinates, checkLanding);
        else
            roam.StartTransfer(patrol, route, now, soldier.StairTimeout);
        return true;
    }

    private async void PlanTransfer(EntityUid leader, ExpeditionSoldierComponent soldier, ExpeditionPatrol patrol,
        ExpeditionRoam roam, ExpeditionStair stair, EntityCoordinates start, bool checkLanding)
    {
        var order = patrol.Order;
        var paths = EntityManager.System<PathfindingSystem>();
        var flags = paths.GetFlags(leader);
        roam.Pending = true;
        try
        {
            var exit = new EntityCoordinates(stair.To, stair.Exit);
            var target = new EntityCoordinates(stair.To, roam.Home);
            var landing = checkLanding
                ? await paths.GetPath(leader, exit, target, roam.LandingRange, CancellationToken.None, flags)
                : await paths.GetRandomPath(leader, roam.StairRange, CancellationToken.None, roam.Nodes, flags,
                    target, roam.LandingRange, landing: exit);
            if (!Current())
                return;
            if (landing.Result != PathResult.Path || !checkLanding && (landing.Path.Count == 0 ||
                Vector2.DistanceSquared(stair.Exit, landing.Path[^1].Box.Center) < roam.LandingRange * roam.LandingRange))
            {
                roam.Reject(stair, _timing.CurTime, soldier.StairRetry);
                return;
            }

            var approach = await paths.GetPath(leader, start, new EntityCoordinates(stair.From, stair.Entrance),
                soldier.PathClearance, CancellationToken.None, flags);
            if (!Current())
                return;
            var now = _timing.CurTime;
            if (approach.Result != PathResult.Path || landing.Path.Exists(node => !node.IsValid()) ||
                !OpenStair(leader, soldier, stair))
            {
                roam.Reject(stair, now, soldier.StairRetry);
                return;
            }
            roam.StartTransfer(patrol, stair, now, soldier.StairTimeout);
        }
        finally
        {
            roam.Pending = false;
        }

        bool Current() => order == patrol.Order && patrol.Grid == stair.From && soldier.Squad?.Patrol == patrol &&
            !soldier.Deleted && HasComp<ActiveNPCComponent>(leader) && _mobs.IsAlive(leader) && !ClaimedRecruit(leader) &&
            _timing.CurTime >= soldier.AlertUntil && _timing.CurTime >= soldier.DefensiveUntil &&
            _timing.CurTime >= soldier.DisengagedUntil && TryComp(leader, out TransformComponent? xform) &&
            xform.ParentUid == stair.From && Vector2.DistanceSquared(start.Position, xform.LocalPosition) <= soldier.StepDistance * soldier.StepDistance;
    }

    private ExpeditionStair? GetStair(TransformComponent xform, int offset)
    {
        if (offset is not (1 or -1) || xform.MapUid is not { } to || xform.ParentUid != to ||
            !_levels.TryMapOffset(to, -offset, out var origin))
            return null;

        var from = origin.Owner;
        var lower = offset > 0 ? from : to;
        if (!TryComp<MapGridComponent>(lower, out var floor))
            return null;
        var tile = xform.LocalPosition.Floored();
        foreach (var ramp in _map.GetAnchoredEntities(lower, floor, tile))
        {
            if (!TryComp<CEZLevelHighGroundComponent>(ramp, out var slope) || !slope.Stick || slope.Corner ||
                slope.HeightCurve is not [>= 1, .., < 1])
                continue;
            var step = -Transform(ramp).LocalRotation.GetCardinalDir().ToIntVec();
            return new ExpeditionStair(from, to, ramp, tile, offset > 0 ? step : -step);
        }
        return null;
    }

    private bool OpenStair(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionStair stair)
    {
        if (!HasComp<CEZLevelHighGroundComponent>(stair.Ramp))
            return false;
        var ramp = Transform(stair.Ramp);
        if (!ramp.Anchored || ramp.LocalPosition.Floored() != stair.Tile ||
            !TryComp<CEZMapComponent>(stair.From, out var map) || !TryComp<CEZMapComponent>(stair.To, out var other) ||
            other.NetworkUid != map.NetworkUid || !TryComp<MapGridComponent>(stair.From, out var from) ||
            !TryComp<MapGridComponent>(stair.To, out var to))
            return false;
        var up = other.Depth == map.Depth + 1;
        var step = -ramp.LocalRotation.GetCardinalDir().ToIntVec();
        return (up || other.Depth == map.Depth - 1) && ramp.ParentUid == (up ? stair.From : stair.To) &&
               stair.Step == (up ? step : -step) &&
               _map.GetTileRef(stair.From, from, stair.Tile).Tile.IsEmpty != up &&
               _map.GetTileRef(stair.To, to, stair.Tile).Tile.IsEmpty == up &&
               Safe(stair.From, from, stair.Tile - stair.Step) && Safe(stair.To, to, stair.Tile + stair.Step);

        bool Safe(EntityUid grid, MapGridComponent floor, Vector2i tile) =>
            !_map.GetTileRef(grid, floor, tile).Tile.IsEmpty && !_turf.IsTileBlocked(grid, tile, CollisionGroup.MobMask, floor) &&
            !EntityManager.System<PathfindingSystem>().HazardousTile(grid, floor, tile) &&
            !BurningTile(grid, floor, tile) && (!CloudTile(grid, floor, tile) || BreathingSafely(uid, soldier, true));
    }

    private ExpeditionStair AlternateLane(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionStair stair)
    {
        if (!TryComp<CEZMapComponent>(stair.From, out var source) || !TryComp<CEZMapComponent>(stair.To, out var target) ||
            !TryComp<CEZLevelsLaddersCacheComponent>(source.Depth < target.Depth ? stair.From : stair.To, out var cache))
            return stair;

        var side = new Vector2i(-stair.Step.Y, stair.Step.X);
        foreach (var tile in (ReadOnlySpan<Vector2i>)[stair.Tile + side, stair.Tile - side])
        {
            if (!cache.Slopes.TryGetValue(tile, out var lane) || lane.Entity == soldier.FailedRamp ||
                !TryComp<CEZLevelHighGroundComponent>(lane.Entity, out var slope) || slope.Corner || !slope.Stick ||
                slope.HeightCurve is not [>= 1, .., < 1])
                continue;
            var alternate = stair with { Ramp = lane.Entity, Tile = tile };
            if (OpenStair(uid, soldier, alternate))
                return alternate;
        }
        return stair;
    }

    internal HTNOperatorStatus UseStairs(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        var now = _timing.CurTime;
        var transform = Transform(uid);
        if (ClaimedRecruit(uid) || !_mobs.IsAlive(uid) || !TryComp<CEZPhysicsComponent>(uid, out var body) || !body.AutoStep ||
            !TryComp<InputMoverComponent>(uid, out var mover) || !mover.CanMove || transform.ParentUid != transform.MapUid)
            return HTNOperatorStatus.Failed;

        if (soldier.Crossing)
        {
            if (soldier.Approach is not { } route || now >= soldier.StairDeadline ||
                transform.ParentUid != route.From && transform.ParentUid != route.To ||
                !TryComp<MapGridComponent>(route.To, out var destination) ||
                _map.GetTileRef(route.To, destination, route.Tile + route.Step).Tile.IsEmpty)
                return HTNOperatorStatus.Failed;

            if (transform.ParentUid == route.From)
            {
                if (!TryComp(route.Ramp, out TransformComponent? ramp) || !ramp.Anchored ||
                    !TryComp<MapGridComponent>(route.From, out var source))
                    return HTNOperatorStatus.Failed;

                var up = ramp.ParentUid == route.From;
                if (_map.GetTileRef(route.From, source, route.Tile).Tile.IsEmpty == up ||
                    _map.GetTileRef(route.To, destination, route.Tile).Tile.IsEmpty != up)
                    return HTNOperatorStatus.Failed;
            }

            var delta = route.Exit - transform.LocalPosition;
            if (transform.ParentUid == route.To && delta.LengthSquared() <= soldier.StepTolerance * soldier.StepTolerance)
                return HTNOperatorStatus.Finished;

            if (delta.LengthSquared() <= float.Epsilon || delta.LengthSquared() > 9f)
                return HTNOperatorStatus.Failed;
            var lateral = delta - (Vector2) route.Step * Vector2.Dot(delta, route.Step);
            if (lateral.LengthSquared() > soldier.PathClearance * soldier.PathClearance)
                delta = lateral;
            var rotation = _mover.GetParentGridAngle(mover);
            mover.CurTickWalkMovement = (-rotation).RotateVec(Vector2.Normalize(delta));
            mover.CurTickSprintMovement = Vector2.Zero;
            mover.LastInputTick = _timing.CurTick;
            mover.LastInputSubTick = ushort.MaxValue;
            var ev = new SpriteMoveEvent(true);
            RaiseLocalEvent(uid, ref ev);
            return HTNOperatorStatus.Continuing;
        }

        if (ExpeditionStairOperator.Route(soldier, transform.ParentUid, now) is not { } stair)
            return HTNOperatorStatus.Finished;
        if (transform.ParentUid != stair.From)
        {
            soldier.ReturnStairs?.Clear();
            return HTNOperatorStatus.Failed;
        }
        if (soldier.Squad?.Patrol?.Roam is { TransitRamps: true } && soldier.Pursuit == null &&
            soldier.ReturnStairs is not { Count: > 0 } && soldier.FailedRamp == stair.Ramp)
            stair = soldier.Approach ?? AlternateLane(uid, soldier, stair);
        if (soldier.Approach != stair)
        {
            soldier.Approach = stair;
            if (!OpenStair(uid, soldier, stair))
                return HTNOperatorStatus.Failed;
            soldier.StairDeadline = now + soldier.StairTimeout;
            var goal = new EntityCoordinates(stair.From, stair.Entrance);
            var steering = EntityManager.System<NPCSteeringSystem>().Register(uid, goal);
            steering.DirectMove = _interaction.InRangeUnobstructed(uid, goal, InteractionSystem.MaxRaycastRange, CollisionGroup.MobMask);
            steering.ArriveOnLineOfSight = false;
            steering.Range = soldier.PathClearance;
            steering.Status = SteeringStatus.Moving;
        }
        if (now >= soldier.StairDeadline || !TryComp<NPCSteeringComponent>(uid, out var path) || path.Status == SteeringStatus.NoPath)
            return HTNOperatorStatus.Failed;
        if (Vector2.DistanceSquared(transform.LocalPosition, stair.Entrance) > soldier.PathClearance * soldier.PathClearance)
        {
            if (path.DirectMove && now >= path.LastStuckTime + soldier.MoveInterval)
                path.DirectMove = false;
            return HTNOperatorStatus.Continuing;
        }
        if (soldier.Squad is { } squad)
        {
            foreach (var member in squad.Members)
            {
                if (member != uid && TryComp<ExpeditionSoldierComponent>(member, out var ally) && ally.Crossing &&
                    ally.Approach?.Ramp == stair.Ramp && ally.StairDeadline > now)
                    return HTNOperatorStatus.Continuing;
            }
        }
        if (!OpenStair(uid, soldier, stair))
            return HTNOperatorStatus.Failed;
        EntityManager.System<NPCSteeringSystem>().Unregister(uid, path);
        soldier.Crossing = true;
        soldier.StairAwakeUntil = soldier.StairDeadline = now + soldier.StairTimeout;
        return HTNOperatorStatus.Continuing;
    }
}
