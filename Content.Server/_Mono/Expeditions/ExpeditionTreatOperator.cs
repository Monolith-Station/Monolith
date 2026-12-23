using System.Threading;
using System.Threading.Tasks;
using Content.Server.Medical.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionTreatOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField(required: true)]
    public int MinDamage;

    [DataField(required: true)]
    public TimeSpan Retry;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return (_entities.System<ExpeditionSquadSystem>().NeedsTreatment(uid, MinDamage), null);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        var squads = _entities.System<ExpeditionSquadSystem>();
        if (squads.NeedsTreatment(uid, MinDamage))
        {
            soldier.NextTreatment = _timing.CurTime + Retry;
            squads.Treat(uid, soldier);
        }
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        if (_entities.System<SharedHandsSystem>().GetActiveItem(uid) != soldier.DressingItem)
            return HTNOperatorStatus.Finished;

        return _entities.HasComponent<ActiveDoAfterComponent>(uid)
            ? HTNOperatorStatus.Continuing
            : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            _entities.System<ExpeditionSquadSystem>().ReturnEquipment(uid, soldier, soldier.DressingItem);
    }
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private Content.Shared.Mobs.Systems.MobThresholdSystem _thresholds = default!;

    internal bool ShouldWithdraw(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        return TryComp<DamageableComponent>(uid, out var damage) && damage.TotalDamage > 0 &&
            _thresholds.TryGetIncapPercentage(uid, damage.TotalDamage, out var fraction) &&
            (float) fraction.Value >= soldier.WithdrawDamage;
    }

    internal bool SeekingRefuge(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        if (soldier.Refuge is not { } refuge || _timing.CurTime >= soldier.RefugeUntil ||
            Transform(uid).GridUid != refuge.EntityId)
            return false;

        return !_transform.GetMapCoordinates(uid).InRange(_transform.ToMapCoordinates(refuge), soldier.StepTolerance);
    }

    internal bool NeedsTreatment(EntityUid uid, int minimum)
    {
        var soldier = Comp<ExpeditionSoldierComponent>(uid);
        if (!soldier.DressingItem.IsValid() || _timing.CurTime < soldier.NextTreatment ||
            soldier.Contact.IsValid() || soldier.Breach != null || !TryComp<DamageableComponent>(uid, out var damage) ||
            damage.TotalDamage < minimum || !TryComp<HealingComponent>(soldier.DressingItem, out var healing) ||
            !InRig(uid, soldier, soldier.DressingItem) || SeekingRefuge(uid, soldier))
            return false;

        return CanDress(damage, healing);
    }

    private static bool CanDress(DamageableComponent damage, HealingComponent healing)
    {
        foreach (var (type, amount) in healing.Damage.DamageDict)
        {
            if (amount < 0 && damage.Damage.DamageDict.TryGetValue(type, out var injury) && injury > 0)
                return true;
        }
        return false;
    }

    internal void Treat(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        if (TakeEquipment(uid, soldier, soldier.DressingItem))
            _interaction.UseInHandInteraction(uid, soldier.DressingItem);
    }
}
