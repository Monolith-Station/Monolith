using System.Numerics;
using Content.Server.Examine;
using Content.Server.Interaction;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionRecoverOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField(required: true)]
    public TimeSpan Timeout;

    [DataField(required: true)]
    public TimeSpan Retry;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        return Available(uid, soldier) && LocateGun(uid, soldier, blackboard, out _);
    }

    private bool LocateGun(EntityUid uid, ExpeditionSoldierComponent soldier, NPCBlackboard blackboard, out bool visible)
    {
        var vision = blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(_entities), _entities);
        visible = _entities.System<ExamineSystem>().InRangeUnOccluded(uid, soldier.DroppedGun, vision);
        if (visible)
            return true;

        var drop = soldier.DropPosition;
        var gun = _entities.GetComponent<TransformComponent>(soldier.DroppedGun);
        var owner = _entities.GetComponent<TransformComponent>(uid);
        return drop.EntityId == gun.ParentUid && drop.EntityId == owner.ParentUid &&
               Vector2.DistanceSquared(drop.Position, gun.LocalPosition) <= soldier.StepTolerance * soldier.StepTolerance &&
               Vector2.DistanceSquared(drop.Position, owner.LocalPosition) <= vision * vision;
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

        if (!LocateGun(uid, soldier, blackboard, out var visible) ||
            _entities.TryGetComponent<NPCSteeringComponent>(uid, out var step) && step.Status == SteeringStatus.NoPath)
        {
            soldier.DroppedGun = default;
            return HTNOperatorStatus.Failed;
        }

        var destination = visible ? new EntityCoordinates(gun, Vector2.Zero) : soldier.DropPosition;
        var steering = _entities.System<NPCSteeringSystem>().Register(uid, destination);
        steering.ArriveOnLineOfSight = false;
        steering.Range = visible ? InteractionSystem.InteractionRange - soldier.StepTolerance : soldier.StepTolerance;
        steering.InRangeMaxSpeed = 0.03f;
        return HTNOperatorStatus.Continuing;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        _entities.System<NPCSteeringSystem>().Unregister(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner));
    }
}
