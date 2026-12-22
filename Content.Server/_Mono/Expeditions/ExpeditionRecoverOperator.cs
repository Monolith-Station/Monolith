using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Examine;
using Content.Server.Interaction;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionRecoverOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField(required: true)]
    public TimeSpan Timeout;

    [DataField(required: true)]
    public TimeSpan Retry;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        return (Available(uid, soldier) && _entities.System<ExamineSystem>().InRangeUnOccluded(uid,
            soldier.DroppedGun, blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(_entities), _entities)), null);
    }

    private bool Available(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        return soldier.DroppedGun.IsValid() && _timing.CurTime < soldier.DroppedAt + Timeout &&
               _entities.TryGetComponent<TransformComponent>(soldier.DroppedGun, out var item) &&
               !item.Anchored && _entities.GetComponent<TransformComponent>(uid).GridUid == item.ParentUid &&
               !_entities.HasComponent<ActorComponent>(uid) && _entities.System<MobStateSystem>().IsAlive(uid) &&
               _entities.System<SharedHandsSystem>().GetActiveItem(uid) == null;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        if (!Available(uid, soldier))
            return HTNOperatorStatus.Failed;

        if (_timing.CurTime < soldier.NextPickup)
            return HTNOperatorStatus.Continuing;

        soldier.NextPickup = _timing.CurTime + Retry;
        var gun = soldier.DroppedGun;
        var actions = _entities.System<ActionBlockerSystem>();
        if (!actions.CanInteract(uid, gun))
            return HTNOperatorStatus.Continuing;

        if (_entities.System<InteractionSystem>().InRangeUnobstructed(uid, gun))
        {
            if (!_entities.System<SharedHandsSystem>().TryPickup(uid, gun))
                return HTNOperatorStatus.Continuing;

            soldier.DroppedGun = default;
            return HTNOperatorStatus.Finished;
        }

        if (!actions.CanMove(uid))
            return HTNOperatorStatus.Continuing;

        var vision = blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(_entities), _entities);
        if (!_entities.System<ExamineSystem>().InRangeUnOccluded(uid, gun, vision) ||
            _entities.TryGetComponent<NPCSteeringComponent>(uid, out var step) && step.Status == SteeringStatus.NoPath)
        {
            soldier.DroppedGun = default;
            return HTNOperatorStatus.Failed;
        }

        var steering = _entities.System<NPCSteeringSystem>().Register(uid, new EntityCoordinates(gun, Vector2.Zero));
        steering.ArriveOnLineOfSight = false;
        steering.Range = InteractionSystem.InteractionRange - soldier.StepTolerance;
        steering.InRangeMaxSpeed = 0.03f;
        return HTNOperatorStatus.Continuing;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        _entities.System<NPCSteeringSystem>().Unregister(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner));
    }
}
