using System.Numerics;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Explosion.EntitySystems;
using Content.Server.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._ES.TileFires;
using Content.Shared.Atmos.Components;
using Content.Shared.CombatMode;
using Content.Shared.Explosion.Components;
using Content.Shared.Flash.Components;
using Content.Shared.Physics;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionEscapeOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        return _entities.System<ExpeditionSquadSystem>().Escape(uid, soldier, false);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(uid);
        if (_timing.CurTime < soldier.CheckDanger)
            return HTNOperatorStatus.Continuing;
        soldier.CheckDanger = _timing.CurTime + soldier.LaneRetry;
        return _entities.System<ExpeditionSquadSystem>().Escape(uid, soldier, true)
            ? HTNOperatorStatus.Continuing : HTNOperatorStatus.Finished;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _entities.System<NPCSteeringSystem>().Unregister(uid);
    }
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private FlammableSystem _flammable = default!;

    private List<Vector2> _danger = new();
    private HashSet<Entity<ExpeditionSoldierComponent>> _crowd = new();
    private List<Vector2> _bystanders = new();

    internal bool BurningTile(EntityUid grid, MapGridComponent floor, Vector2i tile)
    {
        if (_atmos.IsHotspotActive(grid, tile))
            return true;
        foreach (var ent in _map.GetAnchoredEntities(grid, floor, tile))
        {
            if (HasComp<ESTileFireComponent>(ent) && TryComp<FlammableComponent>(ent, out var fire) && fire.OnFire)
                return true;
        }
        return false;
    }

    private float FireGap(EntityUid grid, MapGridComponent floor, Vector2 position, float clearance, out Vector2 toward)
    {
        var local = _map.WorldToLocal(grid, floor, position);
        var radius = new Vector2(clearance);
        var minimum = _map.LocalToTile(grid, floor, new EntityCoordinates(grid, local - radius));
        var maximum = _map.LocalToTile(grid, floor, new EntityCoordinates(grid, local + radius));
        var nearest = clearance * clearance;
        toward = Vector2.Zero;
        for (var x = minimum.X; x <= maximum.X; x++)
        for (var y = minimum.Y; y <= maximum.Y; y++)
        {
            var corner = new Vector2(x, y) * floor.TileSize;
            var delta = Vector2.Clamp(local, corner, corner + floor.TileSizeVector) - local;
            var gap = delta.LengthSquared();
            if (gap >= nearest || !BurningTile(grid, floor, new Vector2i(x, y)))
                continue;
            nearest = gap;
            toward = delta;
        }
        return MathF.Sqrt(nearest);
    }

    internal bool Escape(EntityUid uid, ExpeditionSoldierComponent soldier, bool act)
    {
        var xform = Transform(uid);
        if (HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || xform.GridUid is not { } grid ||
            !TryComp<MapGridComponent>(grid, out var floor))
            return false;

        var here = _transform.GetMapCoordinates(uid);
        var burning = TryComp<FlammableComponent>(uid, out var fire) && fire.OnFire && fire.CanExtinguish &&
                      fire.CanResistFire && (fire.Resisting || fire.FireStacks >= soldier.RollStacks &&
                          _timing.CurTime >= soldier.RollAfter && _actions.CanInteract(uid, null));
        var tile = _map.TileIndicesFor(grid, floor, here);
        var hot = BurningTile(grid, floor, tile);
        var cloud = CloudTile(grid, floor, tile) && !BreathingSafely(uid, soldier, true);
        var heading = Vector2.Zero;
        if (!hot && TryComp<PhysicsComponent>(uid, out var body) && body.LinearVelocity.LengthSquared() > 0.01f)
        {
            var next = _map.TileIndicesFor(grid, floor, xform.Coordinates.Offset(body.LinearVelocity * (float) soldier.CombatInterval.TotalSeconds));
            if (next != tile && BurningTile(grid, floor, next))
                heading = _transform.GetWorldRotation(grid).RotateVec(Vector2.Normalize(body.LinearVelocity));
        }

        _danger.Clear();
        EntityUid loose = default;
        var timers = EntityQueryEnumerator<ActiveTimerTriggerComponent, TransformComponent>();
        while (timers.MoveNext(out var item, out var timer, out var transform))
        {
            if (transform.GridUid != grid || transform.ParentUid != grid || timer.TimeRemaining <= 0 ||
                !HasComp<OnUseTimerTriggerComponent>(item))
                continue;
            var position = _transform.GetMapCoordinates(transform);
            if (!here.InRange(position, soldier.DangerRange) ||
                !_examine.InRangeUnOccluded(uid, item, soldier.DangerRange) || !CanDistinguish(uid, soldier, item))
                continue;
            if (TryComp<SmokeOnTriggerComponent>(item, out var smoke) && !HasComp<ExplosiveComponent>(item) &&
                !HasComp<FlashOnTriggerComponent>(item) &&
                (!SmokeOnTriggerSystem.CarriesReagents(smoke) || BreathingSafely(uid, soldier, true)))
                continue;
            if (!act)
                return true;
            _danger.Add(position.Position);
            loose = item;
        }
        var flashed = HasComp<FlashedComponent>(uid);
        if (_danger.Count == 1 && soldier.Throwbacks is { } types && !flashed && !burning && !hot && !cloud &&
            !Blinded(uid) && !Transform(loose).Anchored && !HasComp<Content.Shared.Throwing.ThrownItemComponent>(loose) &&
            MetaData(loose).EntityPrototype is { } prototype && types.TryGetValue(prototype.ID, out var blastRange) &&
            TryComp<ActiveTimerTriggerComponent>(loose, out var fuse) &&
            DiscardGrenade(uid, soldier, loose, fuse, blastRange))
            return false;
        if (!flashed && !hot && !cloud && !burning && _danger.Count == 0 && Count<ESTileFireComponent>() > 0 &&
            !soldier.Contact.IsValid() && soldier.Breach == null && soldier.Rescue == null &&
            _timing.CurTime >= soldier.UnderFireUntil && !SeekingRefuge(uid, soldier) &&
            BashFire(uid, soldier, grid, floor, tile, act))
            return true;
        if (!act || _danger.Count == 0 && !hot && !cloud && heading == Vector2.Zero && !burning)
            return flashed || burning || hot || cloud || heading != Vector2.Zero;

        var steering = EntityManager.System<NPCSteeringSystem>();
        var clearance = soldier.FireClearance;
        var gap = hot ? 0f : clearance;
        if (burning && !hot)
        {
            gap = FireGap(grid, floor, here.Position, clearance, out var toward);
            if (toward.LengthSquared() > float.Epsilon)
                heading = _transform.GetWorldRotation(grid).RotateVec(Vector2.Normalize(toward));
        }
        _bystanders.Clear();
        if (burning || hot)
        {
            _crowd.Clear();
            _lookup.GetEntitiesInRange(here, soldier.PositionSpacing, _crowd,
                LookupFlags.Dynamic | LookupFlags.Approximate);
            foreach (var (other, _) in _crowd)
            {
                if (other == uid || Transform(other).GridUid != grid || !_mobs.IsAlive(other))
                    continue;
                var point = _transform.GetWorldPosition(other);
                if (Vector2.DistanceSquared(point, here.Position) < soldier.PositionSpacing * soldier.PositionSpacing &&
                    _examine.InRangeUnOccluded(uid, other, soldier.PositionSpacing))
                    _bystanders.Add(point);
            }
        }
        if (_danger.Count != 0 || hot || cloud || gap < clearance || heading != Vector2.Zero || _bystanders.Count > 0)
        {
            if (TryComp<NPCSteeringComponent>(uid, out var step) && step.Status == SteeringStatus.Moving &&
                _timing.CurTime < soldier.EscapeUntil)
                return true;
            if (EscapeRoute(grid, floor, soldier, here, heading, hot, cloud, BreathingSafely(uid, soldier, false), gap, out var destination))
            {
                ExpeditionWeaponOperator.Lower(EntityManager, uid, soldier);
                var move = steering.Register(uid, destination);
                move.DirectMove = true;
                move.ArriveOnLineOfSight = false;
                move.Status = SteeringStatus.Moving;
                move.Range = soldier.StepTolerance;
                move.InRangeMaxSpeed = 0.03f;
                soldier.EscapeUntil = _timing.CurTime + soldier.CombatInterval;
                return true;
            }
        }
        steering.Unregister(uid);
        if (burning && !hot && gap >= soldier.PathClearance && !fire!.Resisting)
        {
            _flammable.Resist(uid, fire);
            if (fire.ResistCompleteTime is { } end)
                soldier.RollAfter = end + soldier.RollRecovery;
        }
        return burning || _danger.Count != 0 || hot || cloud;
    }

    private bool BashFire(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid, MapGridComponent floor,
        Vector2i tile, bool act)
    {
        var held = _hands.GetActiveItem(uid);
        var gun = held ?? soldier.SlungGun;
        if (!TryComp<MeleeWeaponComponent>(gun, out var weapon) || weapon.NextAttack > _timing.CurTime ||
            !HasComp<GunComponent>(gun) || !HasComp<AltFireMeleeComponent>(gun) || Blinded(uid) ||
            held == null && !ExpeditionArmedPrecondition.IsSlung(EntityManager, uid, soldier))
            return false;

        for (var x = -1; x <= 1; x++)
        for (var y = -1; y <= 1; y++)
        foreach (var target in _map.GetAnchoredEntities(grid, floor, tile + new Vector2i(x, y)))
        {
            if (!TryComp<ESTileFireComponent>(target, out var flame) || flame.MeleeStackReduction <= 0 ||
                !TryComp<FlammableComponent>(target, out var fire) || !fire.OnFire || !fire.CanExtinguish ||
                !_interaction.InRangeUnobstructed(uid, target, weapon.Range))
                continue;
            if (!act)
                return true;
            if (held == null && !ExpeditionWeaponOperator.Draw(EntityManager, uid, soldier) ||
                TryComp<WieldableComponent>(gun, out var wield) && !wield.Wielded &&
                !EntityManager.System<SharedWieldableSystem>().TryWield(gun, wield, uid))
                return false;

            _steering.Unregister(uid);
            var combat = EntityManager.System<SharedCombatModeSystem>();
            var active = combat.IsInCombatMode(uid);
            if (!active)
                combat.SetInCombatMode(uid, true);
            var hit = EntityManager.System<SharedMeleeWeaponSystem>().AttemptLightAttack(uid, gun, weapon, target);
            if (!active)
                combat.SetInCombatMode(uid, false);
            if (hit && soldier.NextShot < weapon.NextAttack)
                soldier.NextShot = weapon.NextAttack;
            return hit;
        }
        return false;
    }

    private bool EscapeRoute(EntityUid grid, MapGridComponent floor, ExpeditionSoldierComponent soldier,
        MapCoordinates here, Vector2 heading, bool hot, bool cloud, bool protectedAir, float initialGap, out EntityCoordinates destination)
    {
        destination = default;
        if (soldier.StepTolerance <= 0)
            return false;
        var start = here.Position;
        var away = -heading;
        var nearest = float.MaxValue;
        foreach (var point in _danger)
        {
            var distance = Vector2.DistanceSquared(start, point);
            if (distance >= nearest)
                continue;
            nearest = distance;
            away = start - point;
        }
        away = away.LengthSquared() < 0.01f ? Vector2.UnitX : Vector2.Normalize(away);
        var best = float.MinValue;
        var filter = new QueryFilter { MaskBits = (int) CollisionGroup.MobMask };
        for (var i = 0; i < 8; i++)
        {
            var direction = new Angle(i * Math.PI / 4).RotateVec(away);
            var edge = new Vector2(-direction.Y, direction.X) * soldier.PathClearance;
            var stride = _danger.Count != 0 || cloud ? soldier.DangerRange : soldier.StepDistance;
            var crossed = 0f;
            var previous = Vector2i.Zero;
            var onFire = false;
            var gas = false;
            var leftCloud = !cloud;
            for (var d = soldier.StepTolerance; d <= stride + soldier.StepTolerance; d += soldier.StepTolerance)
            {
                var offset = direction * d;
                var point = start + offset;
                if (!_map.TryGetTileRef(grid, floor, point, out var tile) || tile.Tile.IsEmpty)
                    break;
                if (d == soldier.StepTolerance || previous != tile.GridIndices)
                {
                    if (_turf.IsTileBlocked(tile, CollisionGroup.MobMask) ||
                        EntityManager.System<Content.Server.NPC.Pathfinding.PathfindingSystem>().HazardousTile(grid, floor, tile.GridIndices))
                        break;
                    previous = tile.GridIndices;
                    onFire = BurningTile(grid, floor, previous);
                    gas = !protectedAir && CloudTile(grid, floor, previous);
                    if (gas && leftCloud)
                        break;
                    if (!gas)
                        leftCloud = true;
                }
                if (onFire)
                {
                    if (!hot)
                        break;
                    crossed += soldier.StepTolerance;
                    continue;
                }
                var gap = float.MaxValue;
                foreach (var threat in _danger)
                    gap = Math.Min(gap, Vector2.DistanceSquared(point, threat));
                if (_danger.Count > 0 && gap <= nearest)
                    continue;
                var target = initialGap < soldier.FireClearance ? soldier.FireClearance + soldier.StepTolerance : soldier.ReloadStep;
                var score = (_danger.Count > 0 ? MathF.Sqrt(gap) : gas ? d - 2 * stride : -MathF.Abs(d - target)) +
                            Vector2.Dot(direction, away) - crossed;
                foreach (var other in _bystanders)
                    score -= Math.Max(0, soldier.PositionSpacing - Vector2.Distance(point, other));
                if (score <= best || d <= soldier.StepTolerance)
                    continue;
                if ((initialGap < soldier.FireClearance || _bystanders.Count > 0) && _danger.Count == 0)
                {
                    var clearance = FireGap(grid, floor, point, soldier.FireClearance, out _);
                    if (clearance < soldier.FireClearance && clearance <= initialGap)
                        continue;
                    if (clearance < soldier.FireClearance)
                        score -= stride + soldier.FireClearance - clearance;
                    if (score <= best)
                        continue;
                }
                if (_rays.CastRayClosest(here.MapId, start, offset, filter).Hit ||
                    _rays.CastRayClosest(here.MapId, start + edge, offset, filter).Hit ||
                    _rays.CastRayClosest(here.MapId, start - edge, offset, filter).Hit)
                    break;
                best = score;
                destination = _transform.ToCoordinates(grid, new MapCoordinates(point, here.MapId));
            }
        }
        return best > float.MinValue;
    }
}
