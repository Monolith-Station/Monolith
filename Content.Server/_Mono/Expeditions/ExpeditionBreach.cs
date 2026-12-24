using System.Numerics;
using Content.Server.Destructible;
using Content.Server.Interaction;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.Salvage.Expeditions;
using Content.Shared.Doors.Components;
using Content.Shared.Explosion.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Physics;
using Content.Shared.Sticky.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionPracticeWallComponent : Component;

[RegisterComponent]
public sealed partial class ExpeditionPracticeComponent : Component
{
    public List<Box2i> Areas = new();
}

[DataDefinition]
public sealed partial class ExpeditionCharge
{
    [DataField(required: true)]
    public EntProtoId Item;

    [DataField(required: true)]
    public float Clearance;

    [DataField(required: true)]
    public TimeSpan ApproachTimeout;

    [DataField(required: true)]
    public float DetourDistance;
}

internal sealed class ExpeditionBreach(EntityUid barrier, EntityUid grid, MapCoordinates fallback, TimeSpan deadline)
{
    public EntityUid Barrier = barrier;
    public EntityUid Grid = grid;
    public MapCoordinates Fallback = fallback;
    public TimeSpan Deadline = deadline;
    public bool Placing;
    public bool Retreating;
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private RayCastSystem _rays = default!;
    [Dependency] private NPCSteeringSystem _steering = default!;
    [Dependency] private DestructibleSystem _destructible = default!;

    private static ProtoId<EntityCategoryPrototype> _structuralBarrier = "StructuralBarrier";

    private bool Breachable(EntityUid wall, EntityUid grid, TransformComponent xform)
    {
        return xform.Anchored && xform.GridUid == grid && !HasComp<DoorComponent>(wall) &&
               TryComp<PhysicsComponent>(wall, out var body) && body.CanCollide &&
               (body.CollisionLayer & (int) CollisionGroup.MobMask) != 0 &&
               MetaData(wall).EntityPrototype is { } prototype &&
               prototype.Categories.Contains(_prototypes.Index(_structuralBarrier)) &&
               _destructible.DestroyedAt(wall) < FixedPoint2.MaxValue;
    }

    private bool IsBreachSite(EntityUid grid, EntityUid entity, bool issuing = false)
    {
        if (HasComp<SalvageExpeditionComponent>(grid) || HasComp<ExpeditionRoadsComponent>(grid))
            return true;
        if (!issuing)
            return HasComp<ExpeditionPracticeWallComponent>(entity);
        if (!TryComp<ExpeditionPracticeComponent>(grid, out var practice) || !TryComp<MapGridComponent>(grid, out var floor))
            return false;

        var tile = _map.LocalToTile(grid, floor, Transform(entity).Coordinates);
        foreach (var area in practice.Areas)
        {
            if (area.ContainsTile(tile))
                return true;
        }
        return false;
    }

    internal bool BeginBreach(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid,
        NPCSteeringComponent? steering, bool assault = false)
    {
        if (soldier.Charge is not { } charge || soldier.HeardOnly || !soldier.Pursue || soldier.HeardDoor != null ||
            HasComp<ActorComponent>(uid) || ShouldWithdraw(uid, soldier) || _timing.CurTime < soldier.DefensiveUntil ||
            Blinded(uid) || _timing.CurTime < soldier.UnderFireUntil || soldier.Contact.IsValid() ||
            !InRig(uid, soldier, soldier.ChargeItem) || !TryComp<OnUseTimerTriggerComponent>(soldier.ChargeItem, out var trigger) ||
            !trigger.StartOnStick || HasComp<ActiveTimerTriggerComponent>(soldier.ChargeItem))
            return false;

        var start = _transform.GetMapCoordinates(uid);
        var offset = soldier.LastKnown.Position - start.Position;
        if (offset.LengthSquared() <= soldier.StepTolerance * soldier.StepTolerance)
            return false;

        if (steering is { Status: SteeringStatus.Moving })
        {
            var previous = _transform.ToCoordinates(grid, start).Position;
            var length = 0f;
            foreach (var node in steering.CurrentPath)
            {
                if (node.GraphUid != grid || !node.IsValid())
                    return false;
                length += Vector2.Distance(previous, node.Box.Center);
                previous = node.Box.Center;
            }
            if (length < offset.Length() + charge.DetourDistance)
                return false;
        }

        if (assault)
        {
            if (!soldier.Report.Equals(soldier.LastKnown) || _timing.CurTime >= soldier.ReportUntil ||
                Exposed(uid, soldier.LastKnown))
                return false;
            var direct = _rays.CastRayClosest(start.MapId, start.Position, offset,
                new QueryFilter { MaskBits = (int) CollisionGroup.MobMask });
            if (!direct.Hit || HasComp<DoorComponent>(direct.Results[0].Entity))
                return false;
            var lateral = Vector2.Normalize(new Vector2(-offset.Y, offset.X)) * soldier.FlankDistance;
            if (Vector2.Dot(start.Position - soldier.Observer.Position, lateral) < 0)
                lateral = -lateral;
            if (TryBreachLine(uid, soldier, charge, grid, start, offset + lateral) ||
                TryBreachLine(uid, soldier, charge, grid, start, offset - lateral))
                return true;
        }
        return TryBreachLine(uid, soldier, charge, grid, start, offset);
    }

    private bool TryBreachLine(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionCharge charge,
        EntityUid grid, MapCoordinates start, Vector2 offset)
    {
        var ray = _rays.CastRayClosest(start.MapId, start.Position, offset, new QueryFilter { MaskBits = (int) CollisionGroup.MobMask });
        if (!ray.Hit)
            return false;

        var wall = ray.Results[0].Entity;
        var xform = Transform(wall);
        if (!IsBreachSite(grid, wall) || !Breachable(wall, grid, xform))
            return false;

        var point = _transform.GetMapCoordinates(xform);
        var exit = start.Position - point.Position;
        if (exit.LengthSquared() <= float.Epsilon || !ClearOfAllies(uid, point, charge.Clearance))
            return false;
        var onward = soldier.LastKnown.Position - point.Position;
        if (_timing.CurTime < soldier.AssaultUntil && (Vector2.Dot(exit, onward) >= 0 ||
            _rays.CastRayClosest(start.MapId, point.Position, onward, new QueryFilter
            {
                MaskBits = (int) CollisionGroup.MobMask,
                IsIgnored = entity => entity == wall,
            }).Hit))
            return false;

        var safe = new MapCoordinates(point.Position + Vector2.Normalize(exit) * (charge.Clearance + soldier.StepTolerance), point.MapId);
        if (!_interaction.InRangeUnobstructed(uid, safe, InteractionSystem.MaxRaycastRange, CollisionGroup.MobMask))
            return false;

        soldier.Breach = new ExpeditionBreach(wall, grid, safe, _timing.CurTime + charge.ApproachTimeout);
        soldier.AssaultUntil = default;
        BreachMove(uid, grid, point, InteractionSystem.InteractionRange - soldier.StepTolerance);
        return true;
    }

    private void BreachMove(EntityUid uid, EntityUid grid, MapCoordinates point, float range)
    {
        var move = _steering.Register(uid, _transform.ToCoordinates(grid, point));
        move.DirectMove = true;
        move.ArriveOnLineOfSight = false;
        move.InRangeMaxSpeed = 0.03f;
        move.Range = range;
        move.Status = SteeringStatus.Moving;
    }

    internal HTNOperatorStatus ContinueBreach(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionBreach breach)
    {
        var now = _timing.CurTime;
        var item = soldier.ChargeItem;
        var wall = breach.Barrier;
        if (soldier.Charge is not { } charge || Transform(uid).GridUid != breach.Grid ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid))
            return HTNOperatorStatus.Failed;

        if (breach.Retreating)
        {
            if (now < breach.Deadline && HasComp<ActiveTimerTriggerComponent>(item))
                return HTNOperatorStatus.Continuing;

            soldier.ChargeItem = default;
            soldier.Breach = null;
            soldier.Search = ExpeditionSearch.None;
            _steering.Unregister(uid);
            return HTNOperatorStatus.Continuing;
        }

        if (now >= breach.Deadline || TerminatingOrDeleted(wall) || TerminatingOrDeleted(item) ||
            !TryComp<StickyComponent>(item, out var sticky))
            return HTNOperatorStatus.Failed;

        if (sticky.StuckTo == wall && TryComp<ActiveTimerTriggerComponent>(item, out var timer))
        {
            breach.Retreating = true;
            breach.Deadline = now + TimeSpan.FromSeconds(timer.TimeRemaining) + soldier.LaneRetry;
            soldier.HoldUntil = breach.Deadline;
            BreachMove(uid, breach.Grid, breach.Fallback, soldier.StepTolerance);
            return HTNOperatorStatus.Continuing;
        }

        if (now >= soldier.AlertUntil || now < soldier.UnderFireUntil || Blinded(uid) ||
            !Transform(wall).Anchored || Transform(wall).GridUid != breach.Grid)
            return HTNOperatorStatus.Failed;

        if (!breach.Placing)
        {
            if (!TryComp<NPCSteeringComponent>(uid, out var step) || step.Status == SteeringStatus.NoPath)
                return HTNOperatorStatus.Failed;
            if (step.Status != SteeringStatus.InRange)
                return HTNOperatorStatus.Continuing;

            _steering.Unregister(uid);
            if (!IsBreachSite(breach.Grid, wall) || !Breachable(wall, breach.Grid, Transform(wall)) ||
                !_interaction.InRangeUnobstructed(uid, wall) ||
                !_interaction.InRangeUnobstructed(uid, breach.Fallback, InteractionSystem.MaxRaycastRange, CollisionGroup.MobMask) ||
                !ClearOfAllies(uid, _transform.GetMapCoordinates(wall), charge.Clearance) ||
                !TakeEquipment(uid, soldier, item) || !_interaction.InteractUsing(uid, item, wall, Transform(wall).Coordinates))
                return HTNOperatorStatus.Failed;

            breach.Placing = true;
            breach.Deadline = now + sticky.StickDelay + soldier.MoveInterval;
        }

        return _hands.GetActiveItem(uid) == item ? HTNOperatorStatus.Continuing : HTNOperatorStatus.Failed;
    }
}
