using System.Numerics;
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
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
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
    public bool Bank;

    [DataField]
    public int MinDamage;

    [DataField]
    public float ScreenDistance;

    [DataField]
    public TimeSpan CornerMemory;

    [DataField]
    public float CornerRadius;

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
        return (soldier.GrenadeItem.IsValid() &&
                _entities.System<ExpeditionSquadSystem>().CanThrow(uid, soldier, out _), null);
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

        var squads = _entities.System<ExpeditionSquadSystem>();
        if (soldier.PrimedLanding != null)
            return squads.ReleaseGrenade(uid, soldier) ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
        if (!squads.ThrowGrenade(uid, soldier))
            return HTNOperatorStatus.Failed;
        return soldier.PrimedLanding != null ? HTNOperatorStatus.Continuing : HTNOperatorStatus.Finished;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (!_entities.TryGetComponent<ExpeditionSoldierComponent>(uid, out var soldier))
            return;

        if (soldier.PrimedLanding != null)
            _entities.System<ExpeditionSquadSystem>().ReleaseGrenade(uid, soldier);
        soldier.GearReady = default;
        soldier.CornerLanding = null;
        _entities.System<ExpeditionSquadSystem>().ReturnEquipment(uid, soldier, soldier.GrenadeItem);
    }
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private ExamineSystem _examine = default!;

    private HashSet<EntityUid> _blast = new();
    private List<(EntityUid Item, EntityCoordinates Point, TimeSpan Until)> _landings = new();

    private bool FreeLanding(MapCoordinates point, float spacing)
    {
        for (var i = _landings.Count - 1; i >= 0; i--)
        {
            var entry = _landings[i];
            if (_timing.CurTime >= entry.Until || !HasComp<ActiveTimerTriggerComponent>(entry.Item) ||
                !entry.Point.IsValid(EntityManager))
            {
                _landings.RemoveAt(i);
                continue;
            }
            if (point.InRange(_transform.ToMapCoordinates(entry.Point), spacing))
                return false;
        }
        return true;
    }

    private bool ThrowLane(MapCoordinates origin, Vector2 delta, float margin, EntityUid target = default)
    {
        var filter = new QueryFilter { MaskBits = (int) CollisionGroup.ThrownItem };
        var forward = Vector2.Normalize(delta);
        var edge = new Vector2(-forward.Y, forward.X) * margin;
        var path = delta + forward * margin;
        return Clear(origin.Position) && Clear(origin.Position + edge) && Clear(origin.Position - edge);

        bool Clear(Vector2 start)
        {
            var hits = _rays.CastRay(origin.MapId, start, path, filter);
            foreach (var hit in hits.Results)
            {
                if (hit.Entity != target)
                    return false;
            }
            return true;
        }
    }

    internal void ConsiderThrow(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        if (soldier.Grenade is not { } grenade || !CanThrow(uid, soldier, out _, true))
            return;

        var wait = soldier.ContactSince + grenade.Exposure + grenade.ReadyTime;
        if (soldier.HoldUntil < wait)
            soldier.HoldUntil = wait;
    }

    internal bool CanThrow(EntityUid uid, ExpeditionSoldierComponent soldier, out EntityCoordinates? corner,
        bool preparing = false, bool starting = false)
    {
        corner = null;
        var now = _timing.CurTime;
        if (soldier.Grenade is not { } grenade || now < soldier.NextThrow || now < soldier.Squad?.NextThrow ||
            grenade.MinDamage > 0 && (!TryComp<DamageableComponent>(uid, out var damage) || damage.TotalDamage < grenade.MinDamage))
            return false;

        if (soldier.Contact.IsValid() || starting && soldier.LastEnemy.IsValid() && now < soldier.LastSample + soldier.CombatInterval)
        {
            if (soldier.Assault != null)
            {
                var limit = soldier.ForceRatio * (soldier.Squad?.Members.Count ?? 1);
                var grid = Transform(uid).GridUid;
                var threats = 0;
                foreach (var threat in soldier.Threats)
                {
                    if (threat.Until > now && threat.Position.EntityId == grid && ++threats >= limit)
                        return false;
                }
            }
            return (preparing || now >= soldier.ContactSince + grenade.Exposure) &&
                   InRig(uid, soldier, soldier.GrenadeItem) && ThrowPosition(uid, soldier, grenade, out _);
        }

        if (grenade.CornerRadius <= 0 || soldier.GrenadeSeen == default || soldier.HeardOnly || Blinded(uid) || now >= soldier.AlertUntil ||
            now + grenade.ReadyTime > soldier.GrenadeSeen + grenade.CornerMemory ||
            !preparing && now < soldier.GrenadeSeen + grenade.Exposure || soldier.Breach != null || soldier.Rescue != null ||
            !InRig(uid, soldier, soldier.GrenadeItem) || !CornerPosition(uid, soldier, grenade, null, out var landing, out _))
            return false;

        corner = landing;
        return true;
    }

    public void ReadyGrenade(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        soldier.GearReady = default;
        if (soldier.Grenade is not { } grenade || !CanThrow(uid, soldier, out var corner, starting: true))
            return;

        var now = _timing.CurTime;
        soldier.NextThrow = now + grenade.Interval;
        if (!TakeEquipment(uid, soldier, soldier.GrenadeItem))
            return;

        soldier.CornerLanding = corner;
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
        if (!ThrowLane(origin, point.Position - origin.Position, soldier.ThrowMargin, target) ||
            !FreeLanding(point, soldier.ThrowSpacing) ||
            grenade.Clearance > 0 && !ClearOfAllies(uid, point, grenade.Clearance))
            return false;

        destination = _transform.ToCoordinates(Transform(uid).ParentUid, point);
        return true;
    }

    private bool CornerPosition(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionGrenade grenade,
        EntityCoordinates? committed, out EntityCoordinates destination, out EntityCoordinates? bank)
    {
        destination = default;
        bank = null;
        var now = _timing.CurTime;
        var grid = soldier.GrenadeContact.EntityId;
        if (now > soldier.GrenadeSeen + grenade.CornerMemory || now >= soldier.AlertUntil || soldier.HeardOnly ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || ShouldWithdraw(uid, soldier) || SeekingRefuge(uid, soldier) ||
            Transform(uid).GridUid != grid || !TryComp<MapGridComponent>(grid, out var floor) ||
            !TryComp<HandsComponent>(uid, out var hands) || now < hands.NextThrowTime)
            return false;

        var origin = _transform.GetMapCoordinates(uid);
        var last = _transform.ToMapCoordinates(soldier.GrenadeContact);
        var offset = last.Position - origin.Position;
        var range = offset.Length();
        if (range < grenade.MinRange || range > hands.ThrowRange + grenade.CornerRadius)
            return false;

        var solid = new QueryFilter { MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.InteractImpassable) };
        var radius = grenade.CornerRadius;
        var forward = offset / range;
        var side = new Vector2(-forward.Y, forward.X);
        if (!_rays.CastRayClosest(last.MapId, last.Position, side * radius, solid).Hit &&
            !_rays.CastRayClosest(last.MapId, last.Position, -side * radius, solid).Hit &&
            !_rays.CastRayClosest(last.MapId, last.Position, -forward * radius, solid).Hit &&
            !_rays.CastRayClosest(last.MapId, last.Position, Vector2.Normalize(side - forward) * radius, solid).Hit &&
            !_rays.CastRayClosest(last.MapId, last.Position, Vector2.Normalize(-side - forward) * radius, solid).Hit)
            return false;

        if (committed is { } fixedPoint)
        {
            if (fixedPoint.EntityId != grid || !Safe(_transform.ToMapCoordinates(fixedPoint).Position, out bank))
                return false;
            destination = fixedPoint;
            return true;
        }

        var center = origin.Position + forward * Math.Min(range, hands.ThrowRange);
        ReadOnlySpan<Vector2> shifts = [Vector2.Zero, side, -side, -forward, side - forward, -side - forward,
            side * 2, -side * 2, -forward * 2];
        foreach (var shift in shifts)
        {
            var point = center + shift * (radius * 0.5f);
            if (!Safe(point, out bank))
                continue;
            destination = _transform.ToCoordinates(grid, new MapCoordinates(point, origin.MapId));
            return true;
        }
        return false;

        bool Safe(Vector2 point, out EntityCoordinates? aim)
        {
            aim = null;
            var landing = new MapCoordinates(point, origin.MapId);
            var distance = Vector2.Distance(point, origin.Position);
            var gap = last.Position - point;
            return distance >= Math.Max(grenade.MinRange, grenade.Clearance) && distance <= hands.ThrowRange &&
                   gap.LengthSquared() <= radius * radius && _map.TryGetTileRef(grid, floor, point, out var tile) &&
                   !tile.Tile.IsEmpty && !_turf.IsTileBlocked(tile, CollisionGroup.ThrownItem) &&
                   (gap.LengthSquared() <= float.Epsilon || !_rays.CastRayClosest(last.MapId, point, gap, solid).Hit) &&
                   FreeLanding(landing, soldier.ThrowSpacing) && ClearOfAllies(uid, landing, grenade.Clearance) &&
                   (ThrowLane(origin, point - origin.Position, soldier.ThrowMargin) ||
                    grenade.Bank && gap.LengthSquared() <= soldier.StepTolerance * soldier.StepTolerance &&
                    BankThrow(uid, soldier, origin, point, hands.ThrowRange, grid, out aim));
        }
    }

    private bool BankThrow(EntityUid uid, ExpeditionSoldierComponent soldier, MapCoordinates origin, Vector2 point,
        float reach, EntityUid grid, out EntityCoordinates? aim)
    {
        aim = null;
        var offset = point - origin.Position;
        var forward = Vector2.Normalize(offset);
        var lateral = new Vector2(-forward.Y, forward.X);
        var filter = new QueryFilter { MaskBits = (int) CollisionGroup.ThrownItem };
        var margin = soldier.ThrowMargin;
        var middle = origin.Position + offset * 0.5f;
        if (soldier.BankReturn <= 0 || margin <= 0)
            return false;
        foreach (var side in (ReadOnlySpan<Vector2>)[lateral, -lateral])
        {
            var wall = _rays.CastRayClosest(origin.MapId, middle, side * soldier.SearchDistance, filter);
            if (!wall.Hit || !Transform(wall.Results[0].Entity).Anchored)
                continue;
            var hit = wall.Results[0];
            var normal = _transform.GetWorldRotation(grid).RotateVec(hit.LocalNormal);
            var surface = hit.Point + normal * margin;
            var start = Vector2.Dot(origin.Position - surface, normal);
            var end = Vector2.Dot(point - surface, normal);
            if (start <= margin || end <= margin || MathF.Abs(Vector2.Dot(forward, normal)) > soldier.BankSlope)
                continue;
            var incoming = offset - normal * (start + end / soldier.BankReturn);
            var travel = incoming.Length();
            if (travel > reach || travel < soldier.ThrowSpacing)
                continue;
            var strike = origin.Position + incoming * (start / (start + end / soldier.BankReturn));
            var touch = _rays.CastRayClosest(origin.MapId, strike + normal * margin, -normal * (3 * margin), filter);
            if (!touch.Hit || !Transform(touch.Results[0].Entity).Anchored ||
                Vector2.Dot(touch.Results[0].LocalNormal, hit.LocalNormal) < 0.99f ||
                Vector2.DistanceSquared(touch.Results[0].Point, strike - normal * margin) > margin * margin ||
                !ClearOfAllies(uid, new MapCoordinates(strike, origin.MapId), soldier.ThrowSpacing))
                continue;
            if (!ClearLeg(origin.Position) || !ClearLeg(point))
                continue;
            aim = _transform.ToCoordinates(grid, new MapCoordinates(origin.Position + incoming, origin.MapId));
            return true;

            bool ClearLeg(Vector2 from)
            {
                var leg = strike - from;
                var along = Vector2.Normalize(leg);
                var edge = new Vector2(-along.Y, along.X) * margin;
                return !_rays.CastRayClosest(origin.MapId, from, leg, filter).Hit &&
                       !_rays.CastRayClosest(origin.MapId, from + edge, leg, filter).Hit &&
                       !_rays.CastRayClosest(origin.MapId, from - edge, leg, filter).Hit;
            }
        }
        return false;
    }

    private bool ClearOfAllies(EntityUid uid, MapCoordinates point, float clearance)
    {
        _blast.Clear();
        _lookup.GetEntitiesIntersecting(point.MapId, Box2.CenteredAround(point.Position, new System.Numerics.Vector2(clearance * 2)),
            _blast, LookupFlags.Dynamic | LookupFlags.Approximate);
        foreach (var other in _blast)
        {
            if (HasComp<ActiveTimerTriggerComponent>(other) && point.InRange(_transform.GetMapCoordinates(other), clearance))
                return false;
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
        EntityCoordinates? bank = null;
        if (soldier.Grenade is not { } grenade || _hands.GetActiveItem(uid) != item || Blinded(uid) ||
            !(soldier.CornerLanding is { } landing
                ? CornerPosition(uid, soldier, grenade, landing, out var destination, out bank)
                : ThrowPosition(uid, soldier, grenade, out destination)) || !_hands.CanDrop(uid, item) ||
            !_actions.CanThrow(uid, item) || !_interaction.UseInHandInteraction(uid, item) ||
            !TryComp<ActiveTimerTriggerComponent>(item, out var timer))
            return false;

        if (soldier.FuseMargin > 0 && grenade.Clearance > 0 && soldier.CornerLanding == null &&
            TryComp<HandsComponent>(uid, out var hands) && hands.BaseThrowspeed > 0)
        {
            var delay = timer.TimeRemaining - hands.ThrowRange / hands.BaseThrowspeed - soldier.FuseMargin;
            if (delay > 0)
            {
                soldier.PrimedLanding = destination;
                soldier.GearReady = _timing.CurTime + TimeSpan.FromSeconds(delay);
                if (soldier.Squad is { } squad)
                    squad.NextThrow = soldier.GearReady + soldier.LaneRetry;
                return true;
            }
        }
        return LaunchGrenade(uid, soldier, item, timer, destination, bank);
    }

    internal bool ReleaseGrenade(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        var planned = soldier.PrimedLanding;
        soldier.PrimedLanding = null;
        var item = soldier.GrenadeItem;
        if (planned == null || soldier.Grenade is not { } grenade || HasComp<ActorComponent>(uid) ||
            !_mobs.IsAlive(uid) || _hands.GetActiveItem(uid) != item || !TryComp<ActiveTimerTriggerComponent>(item, out var timer))
            return false;

        if (!Blinded(uid) && ThrowPosition(uid, soldier, grenade, out var destination))
            return LaunchGrenade(uid, soldier, item, timer, destination);
        return DiscardGrenade(uid, soldier, item, timer, grenade.Clearance, planned.Value);
    }

    private bool DiscardGrenade(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid item,
        ActiveTimerTriggerComponent timer, float clearance, EntityCoordinates? planned = null)
    {
        if (!TryComp<HandsComponent>(uid, out var hands) || hands.ThrowRange < clearance ||
            hands.BaseThrowspeed <= 0 || hands.NextThrowTime > _timing.CurTime ||
            Transform(uid).GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var floor))
            return false;

        var pickup = planned == null;
        var here = _transform.GetMapCoordinates(uid);
        if (pickup && (timer.TimeRemaining < hands.ThrowRange / hands.BaseThrowspeed + soldier.FuseMargin ||
            !_interaction.InRangeUnobstructed(uid, item) || !_actions.CanPickup(uid, item)))
            return false;

        var forward = planned is { } point && point.IsValid(EntityManager) ? _transform.ToMapCoordinates(point).Position - here.Position :
            _transform.GetMapCoordinates(item).Position - here.Position;
        forward = forward.LengthSquared() > float.Epsilon ? Vector2.Normalize(forward) : Vector2.UnitX;
        var side = new Vector2(-forward.Y, forward.X);
        foreach (var direction in (ReadOnlySpan<Vector2>) [forward, side, -side, -forward])
        {
            var delta = direction * hands.ThrowRange;
            var end = new MapCoordinates(here.Position + delta, here.MapId);
            if (!_map.TryGetTileRef(grid, floor, end.Position, out var tile) || tile.Tile.IsEmpty ||
                _turf.IsTileBlocked(tile, CollisionGroup.ThrownItem) || !ThrowLane(here, delta, soldier.ThrowMargin, item) ||
                !FreeLanding(end, soldier.ThrowSpacing) || !ClearOfAllies(uid, end, clearance))
                continue;

            if (pickup)
            {
                if (_hands.GetActiveItem(uid) is { } gun)
                {
                    if (!HasComp<Content.Shared.Weapons.Ranged.Components.GunComponent>(gun) || gun == soldier.SidearmItem)
                        return false;
                    ExpeditionWeaponOperator.Stow(EntityManager, uid, soldier, gun);
                    if (soldier.SlungGun != gun)
                        return false;
                }
                if (!_hands.TryPickup(uid, item))
                    return false;
            }
            if (LaunchGrenade(uid, soldier, item, timer, _transform.ToCoordinates(grid, end)))
                return true;
            if (pickup)
                _hands.TryDrop(uid, item);
            return false;
        }
        return false;
    }

    private static void PrepareEntry(ExpeditionSoldierComponent soldier, TimeSpan flash)
    {
        if (soldier.Assault is not { } assault)
            return;
        soldier.EntryAt = flash;
        soldier.EntryUntil = flash + assault.PushTime;
        soldier.NextMove = flash;
    }

    private bool LaunchGrenade(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid item,
        ActiveTimerTriggerComponent timer, EntityCoordinates destination, EntityCoordinates? bank = null)
    {
        var now = _timing.CurTime;
        var hold = now + TimeSpan.FromSeconds(timer.TimeRemaining);
        if (!_hands.ThrowHeldItem(uid, bank ?? destination) || _hands.GetActiveItem(uid) == item)
            return false;

        _landings.Add((item, destination, hold));
        var entry = soldier.GrenadeItem == item && soldier.Assault != null &&
                    HasComp<Content.Shared.Flash.Components.FlashOnTriggerComponent>(item);
        if (soldier.GrenadeItem == item)
            soldier.GrenadeItem = default;
        if (entry)
            PrepareEntry(soldier, hold);
        if (soldier.HoldUntil < hold)
            soldier.HoldUntil = hold;
        if (soldier.Squad is { } squad)
        {
            if (soldier.Grenade is { } grenade)
                squad.NextThrow = now + grenade.Interval;
            foreach (var member in squad.Members)
            {
                if (!TryComp<ExpeditionSoldierComponent>(member, out var ally))
                    continue;
                if (ally.HoldUntil < hold)
                    ally.HoldUntil = hold;
                if (!entry || member == uid || ally.Assault == null || !ally.Contact.IsValid() ||
                    !_mobs.IsAlive(member) || HasComp<ActorComponent>(member) || ally.ReloadEnd > now ||
                    !ally.LastKnown.InRange(_transform.ToMapCoordinates(destination), ally.FlankDistance) ||
                    !_examine.InRangeUnOccluded(uid, member, soldier.StepDistance + soldier.FlankDistance))
                    continue;
                PrepareEntry(ally, hold);
                entry = false;
            }
        }
        return true;
    }
}
