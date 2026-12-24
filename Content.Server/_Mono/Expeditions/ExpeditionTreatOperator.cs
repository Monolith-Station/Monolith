using System.Threading;
using System.Threading.Tasks;
using Content.Server.Medical.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.Player;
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
        return (_entities.System<ExpeditionSquadSystem>().NeedsTreatment(uid, MinDamage, out _), null);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        var squads = _entities.System<ExpeditionSquadSystem>();
        if (!squads.NeedsTreatment(uid, MinDamage, out var item))
            return;
        soldier.NextTreatment = _timing.CurTime + Retry;
        squads.Treat(uid, soldier, item);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        if (!soldier.TreatmentItem.IsValid() || _entities.System<SharedHandsSystem>().GetActiveItem(uid) != soldier.TreatmentItem ||
            !_entities.TryGetComponent<HealingComponent>(soldier.TreatmentItem, out var healing) ||
            !_entities.TryGetComponent<DamageableComponent>(uid, out var damage) ||
            !_entities.System<ExpeditionSquadSystem>().SafeToTreat(uid, soldier) ||
            !ExpeditionSquadSystem.CanDress(damage, healing, MinDamage))
            return HTNOperatorStatus.Finished;

        return _entities.HasComponent<ActiveDoAfterComponent>(uid)
            ? HTNOperatorStatus.Continuing
            : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            return;
        _entities.System<ExpeditionSquadSystem>().ReturnEquipment(uid, soldier, soldier.TreatmentItem);
        soldier.TreatmentItem = default;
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

    internal bool NeedsTreatment(EntityUid uid, int minimum, out EntityUid item)
    {
        item = default;
        var soldier = Comp<ExpeditionSoldierComponent>(uid);
        if (_timing.CurTime < soldier.NextTreatment || !TryComp<DamageableComponent>(uid, out var damage) ||
            damage.TotalDamage < minimum || !SafeToTreat(uid, soldier))
            return false;

        item = soldier.DressingItem;
        if (InRig(uid, soldier, item) && TryComp<HealingComponent>(item, out var dressing) && CanDress(damage, dressing, minimum))
            return true;
        item = soldier.MeshItem;
        return InRig(uid, soldier, item) && TryComp<HealingComponent>(item, out var mesh) && CanDress(damage, mesh, minimum);
    }

    internal bool SafeToTreat(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        var now = _timing.CurTime;
        return !soldier.Contact.IsValid() && soldier.Breach == null && now >= soldier.UnderFireUntil &&
               !HasComp<ActorComponent>(uid) && _mobs.IsAlive(uid) && !SeekingRefuge(uid, soldier) &&
               (now >= soldier.AlertUntil || !Exposed(uid, soldier.LastKnown));
    }

    internal static bool CanDress(DamageableComponent damage, HealingComponent healing, int minimum = 0)
    {
        var useful = 0f;
        foreach (var (type, amount) in healing.Damage.DamageDict)
        {
            if (amount >= 0 || !damage.Damage.DamageDict.TryGetValue(type, out var injury) || injury <= 0)
                continue;
            useful += Math.Min((float) injury, -(float) amount);
            if (useful >= minimum)
                return true;
        }
        return false;
    }

    internal void Treat(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid item)
    {
        if (!TakeEquipment(uid, soldier, item))
            return;
        soldier.TreatmentItem = item;
        _interaction.UseInHandInteraction(uid, item);
    }
}
