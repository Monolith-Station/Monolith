using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Components;
using Content.Shared._ES.TileFires;
using Content.Shared.Chemistry.Components;
using Content.Shared.Maps;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Physics;
using Content.Shared.Slippery;
using Content.Shared.StepTrigger.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCSteeringSystem
{
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private RayCastSystem _rays = default!;

    private bool QueueBehindSquad(EntityUid uid, NPCSteeringComponent steering, ExpeditionSoldierComponent soldier, TransformComponent xform,
        EntityUid grid, MapGridComponent floor, Vector2 origin, Vector2 direction)
    {
        if (soldier.Squad is not { Members.Count: > 1 } squad || soldier.QueueGap <= 0 ||
            soldier.EscapeUntil > _timing.CurTime || xform.ParentUid != grid ||
            _timing.CurTime >= steering.LastStuckTime + soldier.DetourTime)
            return false;

        var gap = soldier.QueueGap;
        foreach (var member in squad.Members)
        {
            if (member == uid || !_xformQuery.TryGetComponent(member, out var other) || other.ParentUid != grid)
                continue;

            var delta = other.LocalPosition - xform.LocalPosition;
            if (delta.LengthSquared() >= gap * gap || Vector2.Dot(_transform.GetWorldPosition(other) - origin, direction) <= 0 ||
                !TryComp<MobStateComponent>(member, out var state) || state.CurrentState != MobState.Alive ||
                !TryComp<NPCSteeringComponent>(member, out var lead) || lead.Status != SteeringStatus.Moving ||
                !_physicsQuery.TryGetComponent(member, out var body) || Vector2.Dot(body.LinearVelocity, direction) <= 0)
                continue;

            var here = _mapSystem.TileIndicesFor(grid, floor, xform.Coordinates);
            var ahead = _mapSystem.TileIndicesFor(grid, floor, other.Coordinates);
            if (ahead.X != here.X && ahead.Y != here.Y)
                continue;

            var side = ahead.X != here.X || ahead == here && MathF.Abs(delta.X) > MathF.Abs(delta.Y)
                ? Vector2i.Up : Vector2i.Right;
            if (!Narrow(ahead, side) && (here == ahead || !Narrow(here, side)))
                continue;

            return true;
        }
        return false;

        bool Narrow(Vector2i tile, Vector2i side) =>
            _turf.IsTileBlocked(grid, tile + side, CollisionGroup.MobMask, floor) &&
            _turf.IsTileBlocked(grid, tile - side, CollisionGroup.MobMask, floor);
    }

    private float ExpeditionWalk(EntityUid uid, NPCSteeringComponent steering, ref Vector2 input, InputMoverComponent mover)
    {
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier) || input.LengthSquared() <= float.Epsilon)
            return 0;

        var xform = _xformQuery.GetComponent(uid);
        var origin = _transform.GetWorldPosition(xform);
        var rotation = _mover.GetParentGridAngle(mover);
        var direction = rotation.RotateVec(Vector2.Normalize(input));
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var floor))
        {
            input = Vector2.Zero;
            steering.Status = SteeringStatus.NoPath;
            return 0;
        }
        var margin = soldier.EdgeLookahead;
        if (_gravity.IsWeightless(uid) && _physicsQuery.TryGetComponent(uid, out var body) &&
            _modifierQuery.TryGetComponent(uid, out var speed) && body.LinearVelocity.LengthSquared() > 0.01f)
        {
            var velocity = body.LinearVelocity;
            var braking = speed.WeightlessAcceleration * speed.WeightlessSprintSpeed;
            var distance = braking > 0 ? velocity.LengthSquared() / (2 * braking) : soldier.StepDistance;
            var drift = Vector2.Normalize(velocity);
            var limit = Math.Min(distance, soldier.StepDistance) + margin;
            for (var d = margin; margin > 0 && d < limit + margin; d += margin)
            {
                if (_mapSystem.TryGetTileRef(grid, floor, origin + drift * Math.Min(d, limit), out var aheadTile) && !aheadTile.Tile.IsEmpty)
                    continue;
                input = (-rotation).RotateVec(-drift);
                return 0;
            }
        }
        var now = _timing.CurTime;
        var here = _mapSystem.TileIndicesFor(grid, floor, xform.Coordinates);
        var unsafeStep = !_mapSystem.TryGetTileRef(grid, floor, origin + direction * margin, out var tile) || tile.Tile.IsEmpty ||
                         here != tile.GridIndices && _pathfindingSystem.HazardousTile(grid, floor, tile.GridIndices);
        if (unsafeStep || now < soldier.SteerUntil || now >= steering.LastStuckTime + soldier.DetourTime)
        {
            var detour = FindStep(soldier, xform, grid, floor, origin, direction, unsafeStep);
            if (unsafeStep)
                steering.DirectMove = false;
            if (detour != Vector2.Zero)
            {
                direction = detour;
                input = (-rotation).RotateVec(direction) * input.Length();
                _mapSystem.TryGetTileRef(grid, floor, origin + direction * margin, out tile);
            }
            else if (unsafeStep)
            {
                input = Vector2.Zero;
                if (steering.CurrentPath.Count == 0 && !steering.Pathfind)
                    steering.Status = SteeringStatus.NoPath;
                return 0;
            }
        }
        if (QueueBehindSquad(uid, steering, soldier, xform, grid, floor, origin, direction))
        {
            input = Vector2.Zero;
            return 0;
        }
        var fires = Count<ESTileFireComponent>() > 0;
        var smoke = Count<SmokeComponent>() > 0;
        if (fires || smoke)
        {
            var squad = EntityManager.System<ExpeditionSquadSystem>();
            if (here != tile.GridIndices &&
                (fires && squad.BurningTile(grid, floor, tile.GridIndices) && !squad.BurningTile(grid, floor, here) ||
                 smoke && squad.CloudTile(grid, floor, tile.GridIndices) && !squad.BreathingSafely(uid, soldier, true) &&
                 !squad.CloudTile(grid, floor, here)))
            {
                input = Vector2.Zero;
                steering.Status = SteeringStatus.NoPath;
                return 0;
            }
        }
        if (soldier.SlipLookahead <= 0)
            return 0;
        if (now < soldier.CheckFooting)
            return soldier.WalkFraction;

        soldier.CheckFooting = now + soldier.FootingInterval;
        soldier.WalkFraction = 0;
        var ahead = direction * soldier.SlipLookahead;
        var clearance = steering.Radius + 0.5f;
        var bounds = Box2.FromTwoPoints(origin, origin + ahead).Enlarged(clearance);
        var nearby = _entSetPool.Get();
        _lookup.GetEntitiesIntersecting(xform.MapID, bounds, nearby,
            LookupFlags.Dynamic | LookupFlags.Static | LookupFlags.Sensors | LookupFlags.Approximate);
        var threshold = float.PositiveInfinity;
        foreach (var item in nearby)
        {
            if (!HasComp<SlipperyComponent>(item) || !TryComp<StepTriggerComponent>(item, out var trigger) ||
                !trigger.Active || trigger.RequiredTriggeredSpeed <= 0 || trigger.RequiredTriggeredSpeed >= threshold)
                continue;

            var hazard = _xformQuery.GetComponent(item);
            var offset = _transform.GetWorldPosition(hazard) - origin;
            var nearest = ahead * Math.Clamp(Vector2.Dot(offset, ahead) / ahead.LengthSquared(), 0f, 1f);
            if (hazard.GridUid != xform.GridUid || (offset - nearest).LengthSquared() > clearance * clearance ||
                !_interaction.InRangeUnobstructed(uid, item, soldier.SlipLookahead + clearance))
                continue;

            threshold = trigger.RequiredTriggeredSpeed;
        }
        _entSetPool.Return(nearby);

        if (float.IsPositiveInfinity(threshold) || !_modifierQuery.TryGetComponent(uid, out var modifier) ||
            modifier.CurrentSprintSpeed < threshold || modifier.CurrentWalkSpeed <= 0)
            return 0;

        soldier.WalkFraction = Math.Min(1, threshold * 0.9f / modifier.CurrentWalkSpeed);
        return soldier.WalkFraction;
    }

    private Vector2 FindStep(ExpeditionSoldierComponent soldier, TransformComponent xform, EntityUid grid,
        MapGridComponent floor, Vector2 origin, Vector2 forward, bool unsafeStep)
    {
        var now = _timing.CurTime;
        var filter = new QueryFilter { MaskBits = (int) CollisionGroup.MobMask };
        var reach = soldier.EdgeLookahead + soldier.PathClearance;
        if (now < soldier.SteerUntil && Clear(soldier.SteerDirection))
            return soldier.SteerDirection;
        if (!unsafeStep && Clear(forward))
            return Vector2.Zero;

        var side = new Vector2(-forward.Y, forward.X);
        foreach (var direction in (ReadOnlySpan<Vector2>)[Vector2.Normalize(forward + side), Vector2.Normalize(forward - side), side, -side])
        {
            if (!Clear(direction))
                continue;
            soldier.SteerDirection = direction;
            soldier.SteerUntil = now + soldier.DetourTime;
            return direction;
        }
        return Vector2.Zero;

        bool Clear(Vector2 direction)
        {
            var step = direction * reach;
            var edge = new Vector2(-direction.Y, direction.X) * soldier.PathClearance;
            return Safe(origin + direction * soldier.EdgeLookahead) && Safe(origin + step) &&
                   Safe(origin + step + edge) && Safe(origin + step - edge) &&
                   !_rays.CastRayClosest(xform.MapID, origin, step, filter).Hit &&
                   !_rays.CastRayClosest(xform.MapID, origin + edge, step, filter).Hit &&
                   !_rays.CastRayClosest(xform.MapID, origin - edge, step, filter).Hit;
        }

        bool Safe(Vector2 point) => _mapSystem.TryGetTileRef(grid, floor, point, out var tile) && !tile.Tile.IsEmpty &&
            !_pathfindingSystem.HazardousTile(grid, floor, tile.GridIndices);
    }
}
