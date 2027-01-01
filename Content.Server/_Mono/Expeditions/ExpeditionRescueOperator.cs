using System.Numerics;
using Content.Server.Atmos.Rotting;
using Content.Server.Medical;
using Content.Server.Medical.Components;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.PowerCell;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Medical;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.Physics;
using Content.Shared.Timing;
using Content.Shared.Traits.Assorted;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionPatientComponent : Component
{
    public EntityUid Rescuer;
}

internal sealed class ExpeditionRescue(EntityUid patient, TimeSpan deadline, MapId map)
{
    public MapId Map = map;
    public EntityUid Patient = patient;
    public TimeSpan Deadline = deadline;
    public TimeSpan SettleUntil;
    public bool Dragging;
    public EntityUid Treatment;
    public EntityUid Sentry;
    public TimeSpan SentryAlert;
    public MapCoordinates Watch;
}

public sealed partial class ExpeditionRescueOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;

    [DataField(required: true)]
    public float Range;

    [DataField(required: true)]
    public float Reach;

    [DataField(required: true)]
    public TimeSpan Timeout;

    [DataField(required: true)]
    public TimeSpan Retry;

    [DataField(required: true)]
    public TimeSpan Quiet;

    [DataField(required: true)]
    public TimeSpan ScanInterval;

    [DataField(required: true)]
    public TimeSpan Settle;

    [DataField(required: true)]
    public float DragDistance;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _entities.System<ExpeditionSquadSystem>().FindCasualty(uid, this) != null;
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _entities.System<ExpeditionSquadSystem>().StartRescue(uid, this);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _entities.System<ExpeditionSquadSystem>().ContinueRescue(uid, this);
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _entities.System<ExpeditionSquadSystem>().EndRescue(uid, this);
    }
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private DefibrillatorSystem _defib = default!;
    [Dependency] private PowerCellSystem _cells = default!;
    [Dependency] private UseDelaySystem _useDelay = default!;
    [Dependency] private RottingSystem _rotting = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    private HashSet<Entity<MobStateComponent>> _casualties = new();

    internal EntityUid? FindCasualty(EntityUid uid, ExpeditionRescueOperator settings)
    {
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier) || soldier.Squad is not { } squad ||
            soldier.NextRescue > _timing.CurTime || soldier.Rescue != null || soldier.Breach != null ||
            soldier.Contact.IsValid() || soldier.UnderFireUntil > _timing.CurTime || HasComp<ActorComponent>(uid) ||
            !_mobs.IsAlive(uid) || Transform(uid).GridUid is not { } grid || !TryComp<NpcFactionMemberComponent>(uid, out var faction))
            return null;

        var range = settings.Range;
        EntityUid? patient = null;
        var here = _transform.GetMapCoordinates(uid);
        foreach (var member in squad.Members)
        {
            if (member != uid && TryComp<ExpeditionSoldierComponent>(member, out var ally) && ally.Squad == squad &&
                TryComp<MobStateComponent>(member, out var state) && state.CurrentState != MobState.Alive)
                Consider(member);
        }
        if (patient != null || soldier.NextCasualtyScan > _timing.CurTime)
            return patient;

        _casualties.Clear();
        _lookup.GetEntitiesInRange(here, range, _casualties, LookupFlags.Dynamic | LookupFlags.Sundries | LookupFlags.Approximate);
        foreach (var (member, state) in _casualties)
        {
            if (state.CurrentState != MobState.Alive && !squad.Members.Contains(member))
                Consider(member);
        }
        if (patient == null)
            soldier.NextCasualtyScan = _timing.CurTime + settings.ScanInterval;
        return patient;

        void Consider(EntityUid member)
        {
            if (!TryComp(member, out TransformComponent? transform) || transform.ParentUid != grid ||
                !_factions.IsMemberOfAny(member, faction.Factions) ||
                !TryComp<PullableComponent>(member, out var body) || body.BeingPulled)
                return;

            var there = _transform.GetMapCoordinates(transform);
            if (!here.InRange(there, range) || !CanDistinguish(uid, soldier, member) ||
                !_occluders.InRangeUnoccluded(here, there, range, ignoreTouching: false) ||
                !RescueItem(uid, soldier, member).IsValid() || ShouldWithdraw(uid, soldier) ||
                SeekingRefuge(uid, soldier) || !SafeToHelp(uid, soldier, member, settings))
                return;

            patient = member;
            range = Vector2.Distance(here.Position, there.Position);
        }
    }

    private EntityUid RescueItem(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid patient)
    {
        if (!TryComp<DamageableComponent>(patient, out var damage))
            return default;

        if (_mobs.IsDead(patient))
        {
            var defib = soldier.DefibrillatorItem;
            if (!InRig(uid, soldier, defib) || HasComp<UnrevivableComponent>(patient) || _rotting.IsRotten(patient) ||
                !TryComp<DefibrillatorComponent>(defib, out var device) ||
                !TryComp<UseDelayComponent>(defib, out var delay) || _useDelay.IsDelayed((defib, delay), device.DelayId) ||
                !_cells.HasActivatableCharge(defib) ||
                !_thresholds.TryGetThresholdForState(patient, MobState.Dead, out var threshold))
                return default;
            if ((float) damage.TotalDamage - EffectiveHealing(damage, device.ZapHeal) < (float) threshold.Value)
                return defib;
        }
        else if (!_mobs.IsCritical(patient))
            return default;

        if (Usable(soldier.DressingItem))
            return soldier.DressingItem;
        return Usable(soldier.MeshItem) ? soldier.MeshItem : default;

        bool Usable(EntityUid item) => InRig(uid, soldier, item) && TryComp<HealingComponent>(item, out var healing) &&
            MedicineFits(damage, healing) && CanDress(damage, healing);
    }

    private bool SafeToHelp(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid patient, ExpeditionRescueOperator settings)
    {
        if (soldier.Squad is not { } squad || soldier.Contact.IsValid() || soldier.UnderFireUntil > _timing.CurTime ||
            TryComp<ExpeditionPatientComponent>(patient, out var claim) && claim.Rescuer != uid &&
            TryComp<ExpeditionSoldierComponent>(claim.Rescuer, out var medic) && medic.Rescue is { } active &&
            active.Patient == patient && active.Deadline > _timing.CurTime && _mobs.IsAlive(claim.Rescuer) ||
            soldier.LastEnemy.IsValid() && _timing.CurTime < soldier.LastSample + settings.Quiet ||
            soldier.HeardOnly && soldier.AlertUntil > _timing.CurTime)
            return false;

        foreach (var member in squad.Members)
        {
            if (member == uid || member == patient || !TryComp<ExpeditionSoldierComponent>(member, out var other) ||
                !_mobs.IsAlive(member))
                continue;
            if (other.Contact.IsValid() && _interaction.InRangeUnobstructed(uid, member, settings.Range, CollisionGroup.Impassable) &&
                (Exposed(uid, other.LastKnown) || Exposed(patient, other.LastKnown)))
                return false;
        }
        return true;
    }

    internal void StartRescue(EntityUid uid, ExpeditionRescueOperator settings)
    {
        if (FindCasualty(uid, settings) is not { } patient)
            return;
        var soldier = Comp<ExpeditionSoldierComponent>(uid);
        soldier.Rescue = new ExpeditionRescue(patient, _timing.CurTime + settings.Timeout, Transform(patient).MapID);
        EnsureComp<ExpeditionPatientComponent>(patient).Rescuer = uid;
        AssignSentry(uid, soldier, soldier.Rescue, settings.Range);
        var destination = Transform(patient).Coordinates;
        var steering = EntityManager.System<NPCSteeringSystem>().Register(uid, destination);
        steering.DirectMove = _interaction.InRangeUnobstructed(uid, destination, settings.Range, CollisionGroup.MobMask);
        steering.Range = settings.Reach;
        steering.ArriveOnLineOfSight = false;
        steering.Status = SteeringStatus.Moving;
    }

    private void AssignSentry(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionRescue rescue, float range)
    {
        if (soldier.Squad is not { } squad)
            return;

        var patient = _transform.GetMapCoordinates(rescue.Patient);
        foreach (var member in squad.Members)
        {
            if (member == uid || member == rescue.Patient || !TryComp<ExpeditionSoldierComponent>(member, out var guard) ||
                guard.Rescue != null || guard.Covering?.Deadline > _timing.CurTime || guard.Contact.IsValid() ||
                guard.Breach != null || guard.Refuge != null || HasComp<ActorComponent>(member) || !_mobs.IsAlive(member) ||
                ShouldWithdraw(member, guard) || !CanDistinguish(member, guard, rescue.Patient))
                continue;

            var post = _transform.GetMapCoordinates(member);
            if (!_occluders.InRangeUnoccluded(post, patient, range, ignoreTouching: false))
                continue;
            rescue.Sentry = member;
            rescue.SentryAlert = guard.AlertUntil;
            rescue.Watch = guard.AlertUntil > _timing.CurTime ? guard.LastKnown :
                new MapCoordinates(post.Position + (post.Position - patient.Position), post.MapId);
            guard.Covering = rescue;
            return;
        }
    }

    internal HTNOperatorStatus ContinueRescue(EntityUid uid, ExpeditionRescueOperator settings)
    {
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier) || soldier.Rescue is not { } rescue ||
            _timing.CurTime >= rescue.Deadline || HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid))
            return HTNOperatorStatus.Failed;

        var patient = rescue.Patient;
        if (!Exists(patient) || _mobs.IsAlive(patient))
            return HTNOperatorStatus.Finished;
        if (!TryComp<NpcFactionMemberComponent>(uid, out var faction) ||
            !_factions.IsMemberOfAny(patient, faction.Factions) ||
            Transform(uid).MapID != rescue.Map ||
            Transform(uid).GridUid is not { } grid || Transform(patient).ParentUid != grid ||
            !TryComp<PullableComponent>(patient, out var body) || body.Puller != (rescue.Dragging ? uid : null) ||
            ShouldWithdraw(uid, soldier) || !SafeToHelp(uid, soldier, patient, settings))
            return HTNOperatorStatus.Failed;

        if (rescue.Treatment.IsValid())
            return HasComp<ActiveDoAfterComponent>(uid) && _hands.GetActiveItem(uid) == rescue.Treatment
                ? HTNOperatorStatus.Continuing : HTNOperatorStatus.Finished;

        if (rescue.SettleUntil == default)
        {
            if (!TryComp<NPCSteeringComponent>(uid, out var steering) || steering.Status == SteeringStatus.NoPath)
                return HTNOperatorStatus.Failed;
            if (steering.Status == SteeringStatus.Moving)
            {
                if (!rescue.Dragging && steering.DirectMove && _timing.CurTime >= steering.LastStuckTime + soldier.MoveInterval)
                    steering.DirectMove = false;
                return HTNOperatorStatus.Continuing;
            }
            EntityManager.System<NPCSteeringSystem>().Unregister(uid);
            if (rescue.Dragging)
            {
                if (!_pulling.TryStopPull(patient, body, uid))
                    return HTNOperatorStatus.Failed;
                rescue.Dragging = false;
            }
            else if (soldier.AlertUntil > _timing.CurTime && (Exposed(patient, soldier.LastKnown) || Exposed(uid, soldier.LastKnown)) &&
                     TryDrag(uid, soldier, grid, patient, settings))
            {
                rescue.Dragging = true;
                return HTNOperatorStatus.Continuing;
            }
            rescue.SettleUntil = _timing.CurTime + settings.Settle;
        }

        if (_timing.CurTime < rescue.SettleUntil)
            return HTNOperatorStatus.Continuing;
        if (soldier.AlertUntil > _timing.CurTime && (Exposed(patient, soldier.LastKnown) || Exposed(uid, soldier.LastKnown)) ||
            !_interaction.InRangeUnobstructed(uid, patient))
            return HTNOperatorStatus.Failed;

        var item = RescueItem(uid, soldier, patient);
        if (!item.IsValid() || !TakeEquipment(uid, soldier, item))
            return HTNOperatorStatus.Failed;
        rescue.Treatment = item;
        if (item == soldier.DefibrillatorItem)
        {
            if (!_toggle.IsActivated(item) && !_toggle.TryActivate(item, uid) || !_defib.TryStartZap(item, patient, uid))
                return HTNOperatorStatus.Failed;
        }
        else if (!_interaction.InteractUsing(uid, item, patient, Transform(patient).Coordinates))
            return HTNOperatorStatus.Failed;
        return HTNOperatorStatus.Continuing;
    }

    private bool Exposed(EntityUid uid, MapCoordinates danger)
    {
        var here = _transform.GetMapCoordinates(uid);
        return here.MapId == danger.MapId && !_rays.CastRayClosest(here.MapId, here.Position, danger.Position - here.Position,
            new QueryFilter { MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.InteractImpassable) }).Hit;
    }

    private bool TryDrag(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid, EntityUid patient,
        ExpeditionRescueOperator settings)
    {
        if (!TryComp<PullerComponent>(uid, out var puller) || puller.Pulling != null ||
            !_interaction.InRangeUnobstructed(uid, patient) || !TryComp<MapGridComponent>(grid, out var floor))
            return false;
        var here = _transform.GetMapCoordinates(uid);
        var casualty = _transform.GetWorldPosition(patient);
        var away = here.Position - soldier.LastKnown.Position;
        if (away.LengthSquared() <= float.Epsilon)
            return false;
        away = Vector2.Normalize(away);
        var side = new Vector2(-away.Y, away.X);
        ReadOnlySpan<Vector2> routes = [away, Vector2.Normalize(away + side), Vector2.Normalize(away - side), side, -side];
        var solid = new QueryFilter { MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.InteractImpassable) };
        var path = new QueryFilter { MaskBits = (int) CollisionGroup.MobMask };
        foreach (var distance in (ReadOnlySpan<float>)[settings.DragDistance, settings.DragDistance * 0.75f, settings.DragDistance * 0.5f])
        foreach (var route in routes)
        {
            var goal = here.Position + route * distance;
            var trailing = goal - route * settings.Reach;
            if (!_map.TryGetTileRef(grid, floor, goal, out var tile) || tile.Tile.IsEmpty ||
                !_map.TryGetTileRef(grid, floor, trailing, out var rear) || rear.Tile.IsEmpty ||
                !_rays.CastRayClosest(here.MapId, goal, soldier.LastKnown.Position - goal, solid).Hit ||
                !_rays.CastRayClosest(here.MapId, trailing, soldier.LastKnown.Position - trailing, solid).Hit ||
                _rays.CastRayClosest(here.MapId, here.Position, goal - here.Position, path).Hit ||
                _rays.CastRayClosest(here.MapId, casualty, trailing - casualty, path).Hit)
                continue;

            if (_hands.GetActiveItem(uid) is { } gun && HasComp<GunComponent>(gun))
            {
                if (gun == soldier.SidearmItem)
                    ReturnEquipment(uid, soldier, gun);
                else
                    ExpeditionWeaponOperator.Stow(EntityManager, uid, soldier, gun);
            }
            if (puller.Pulling != null || !TryComp<PullableComponent>(patient, out var body) || body.BeingPulled ||
                !_pulling.TryStartPull(uid, patient, puller, body))
                return false;
            var destination = _transform.ToCoordinates(grid, new MapCoordinates(goal, here.MapId));
            var steering = EntityManager.System<NPCSteeringSystem>().Register(uid, destination);
            steering.ArriveOnLineOfSight = false;
            steering.DirectMove = true;
            steering.Range = soldier.StepTolerance;
            steering.Status = SteeringStatus.Moving;
            return true;
        }
        return false;
    }

    internal void EndRescue(EntityUid uid, ExpeditionRescueOperator settings)
    {
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier) || soldier.Rescue is not { } rescue)
            return;
        soldier.Rescue = null;
        if (rescue.Sentry.IsValid() && TryComp<ExpeditionSoldierComponent>(rescue.Sentry, out var guard) && guard.Covering == rescue)
            guard.Covering = null;
        soldier.NextRescue = _timing.CurTime + settings.Retry;
        EntityManager.System<NPCSteeringSystem>().Unregister(uid);
        if (rescue.Dragging && TryComp<PullableComponent>(rescue.Patient, out var body) && body.Puller == uid)
            _pulling.TryStopPull(rescue.Patient, body, uid);
        if (TryComp<ExpeditionPatientComponent>(rescue.Patient, out var claim) && claim.Rescuer == uid)
            RemCompDeferred<ExpeditionPatientComponent>(rescue.Patient);
        if (rescue.Treatment == soldier.DefibrillatorItem && Exists(rescue.Treatment) && _hands.GetActiveItem(uid) == rescue.Treatment)
            _toggle.TryDeactivate(rescue.Treatment, uid);
        ReturnEquipment(uid, soldier, rescue.Treatment);
    }
}
