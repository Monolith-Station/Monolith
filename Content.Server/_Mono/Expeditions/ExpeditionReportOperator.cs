using System.Threading;
using System.Threading.Tasks;
using Content.Server.Interaction;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionReportOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return (_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier) &&
                soldier.ReportUntil > _timing.CurTime, null);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        var xform = _entities.GetComponent<TransformComponent>(uid);
        if (xform.GridUid is not { } grid || soldier.Report.MapId != xform.MapID ||
            soldier.ReportUntil <= _timing.CurTime || _entities.HasComponent<ActorComponent>(uid))
            return;

        var destination = _entities.System<SharedTransformSystem>().ToCoordinates(grid, soldier.Report);
        var steering = _entities.System<NPCSteeringSystem>().Register(uid, destination);
        steering.DirectMove = _entities.System<InteractionSystem>().InRangeUnobstructed(uid, destination,
            InteractionSystem.MaxRaycastRange, CollisionGroup.MobMask);
        steering.ArriveOnLineOfSight = true;
        steering.Range = soldier.RetreatRange;
        steering.Status = SteeringStatus.Moving;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entities.TryGetComponent<NPCSteeringComponent>(uid, out var steering) ||
            steering.Status == SteeringStatus.NoPath || _entities.HasComponent<ActorComponent>(uid))
            return HTNOperatorStatus.Failed;

        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        return steering.Status == SteeringStatus.InRange || soldier.ReportUntil <= _timing.CurTime
            ? HTNOperatorStatus.Finished
            : HTNOperatorStatus.Continuing;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _entities.System<NPCSteeringSystem>().Unregister(uid);
        if (status != HTNOperatorStatus.BetterPlan && _entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            soldier.ReportUntil = default;
    }
}
