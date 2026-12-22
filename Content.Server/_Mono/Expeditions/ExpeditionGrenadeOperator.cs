using System.Threading;
using System.Threading.Tasks;
using Content.Server.Examine;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Content.Shared.Hands.Components;
using Content.Shared.NPC.Components;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

[DataDefinition]
public sealed partial class ExpeditionGrenade
{
    [DataField(required: true)]
    public EntProtoId Item;

    [DataField(required: true)]
    public float MinRange;

    [DataField]
    public float Clearance;

    [DataField]
    public int MinDamage;

    [DataField]
    public float ScreenDistance;

    [DataField(required: true)]
    public TimeSpan Exposure;

    [DataField(required: true)]
    public TimeSpan ReadyTime;

    [DataField(required: true)]
    public TimeSpan Interval;
}

public sealed partial class ExpeditionGrenadeOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        return (soldier.Contact.IsValid() && soldier.GrenadeItem.IsValid() &&
                _entities.System<ExpeditionSquadSystem>().CanThrow(uid, soldier), null);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        _entities.System<ExpeditionSquadSystem>().ReadyGrenade(uid, soldier);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        if (soldier.GearReady == default)
            return HTNOperatorStatus.Failed;
        if (_timing.CurTime < soldier.GearReady)
            return HTNOperatorStatus.Continuing;

        return _entities.System<ExpeditionSquadSystem>().ThrowGrenade(uid, soldier)
            ? HTNOperatorStatus.Finished
            : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            return;

        soldier.GearReady = default;
        _entities.System<ExpeditionSquadSystem>().ReturnEquipment(uid, soldier, soldier.GrenadeItem);
    }
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private ExamineSystem _examine = default!;

    private HashSet<EntityUid> _blast = new();

    internal void ConsiderThrow(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        if (soldier.Grenade is not { } grenade || !CanThrow(uid, soldier, true))
            return;

        var wait = soldier.ContactSince + grenade.Exposure + grenade.ReadyTime;
        if (soldier.HoldUntil < wait)
            soldier.HoldUntil = wait;
    }

    public bool CanThrow(EntityUid uid, ExpeditionSoldierComponent soldier, bool preparing = false)
    {
        var now = _timing.CurTime;
        return soldier.Grenade is { } grenade && (preparing || now >= soldier.ContactSince + grenade.Exposure) &&
               now >= soldier.NextThrow && !(now < soldier.Squad?.NextThrow) &&
               (grenade.MinDamage <= 0 || TryComp<DamageableComponent>(uid, out var damage) && damage.TotalDamage >= grenade.MinDamage) &&
               InRig(uid, soldier, soldier.GrenadeItem) && ThrowPosition(uid, soldier, grenade, out _);
    }

    public void ReadyGrenade(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        soldier.GearReady = default;
        if (soldier.Grenade is not { } grenade || !CanThrow(uid, soldier))
            return;

        var now = _timing.CurTime;
        soldier.NextThrow = now + grenade.Interval;
        if (!TakeEquipment(uid, soldier, soldier.GrenadeItem))
            return;

        soldier.GearReady = now + grenade.ReadyTime;
        if (soldier.Squad is { } squad)
            squad.NextThrow = soldier.GearReady + soldier.LaneRetry;
    }

    private bool ThrowPosition(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionGrenade grenade,
        out EntityCoordinates destination)
    {
        destination = default;
        var target = soldier.LastEnemy;
        var now = _timing.CurTime;
        if (HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || !_mobs.IsAlive(target) ||
            _factions.IsEntityFriendly(uid, target) || (MetaData(target).Flags & MetaDataFlags.InContainer) != 0 ||
            !TryComp<HandsComponent>(uid, out var hands) || now < hands.NextThrowTime ||
            !TryComp<HTNComponent>(uid, out var htn))
            return false;

        var board = htn.Blackboard;
        var range = board.GetValueOrDefault<float>(board.GetVisionRadiusKey(EntityManager), EntityManager);
        var origin = _transform.GetMapCoordinates(uid);
        var end = _transform.GetMapCoordinates(target);
        var offset = end.Position - origin.Position;
        var distance = offset.Length();
        if (distance < grenade.MinRange || !origin.InRange(end, range) ||
            !_examine.InRangeUnOccluded(uid, target, range) || !CanDistinguish(uid, soldier, target) ||
            !_interaction.InRangeUnobstructed(uid, target, range, CollisionGroup.ThrownItem))
            return false;

        var reach = Math.Min(distance, hands.ThrowRange);
        if (grenade.ScreenDistance > 0)
            reach = Math.Min(reach, grenade.ScreenDistance);
        if (reach < grenade.Clearance || reach <= 0)
            return false;

        var point = new MapCoordinates(origin.Position + offset * (reach / distance), origin.MapId);
        if (grenade.Clearance > 0 && !ClearOfAllies(uid, point, grenade.Clearance))
            return false;

        destination = _transform.ToCoordinates(Transform(uid).ParentUid, point);
        return true;
    }

    private bool ClearOfAllies(EntityUid uid, MapCoordinates point, float clearance)
    {
        _blast.Clear();
        _lookup.GetEntitiesIntersecting(point.MapId, Box2.CenteredAround(point.Position, new System.Numerics.Vector2(clearance * 2)),
            _blast, LookupFlags.Dynamic | LookupFlags.Approximate);
        foreach (var other in _blast)
        {
            if (other == uid || !HasComp<NpcFactionMemberComponent>(other) || _mobs.IsDead(other) ||
                !_factions.IsEntityFriendly(uid, other))
                continue;
            if (point.InRange(_transform.GetMapCoordinates(other), clearance))
                return false;
        }
        return true;
    }

    public bool ThrowGrenade(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        var item = soldier.GrenadeItem;
        if (soldier.Grenade is not { } grenade || _hands.GetActiveItem(uid) != item ||
            !ThrowPosition(uid, soldier, grenade, out var destination) || !_hands.CanDrop(uid, item) ||
            !_actions.CanThrow(uid, item) || !_interaction.UseInHandInteraction(uid, item) ||
            !TryComp<ActiveTimerTriggerComponent>(item, out var timer))
            return false;

        var now = _timing.CurTime;
        var hold = now + TimeSpan.FromSeconds(timer.TimeRemaining);
        if (!_hands.ThrowHeldItem(uid, destination) || _hands.GetActiveItem(uid) == item)
            return false;

        soldier.GrenadeItem = default;
        if (soldier.HoldUntil < hold)
            soldier.HoldUntil = hold;
        if (soldier.Squad is { } squad)
        {
            squad.NextThrow = now + grenade.Interval;
            foreach (var member in squad.Members)
            {
                if (TryComp<ExpeditionSoldierComponent>(member, out var ally) && ally.HoldUntil < hold)
                    ally.HoldUntil = hold;
            }
        }
        return true;
    }
}
