using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Components;
using Content.Shared._ES.TileFires;
using Content.Shared.Chemistry.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Slippery;
using Content.Shared.StepTrigger.Components;
using Robust.Shared.Map.Components;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCSteeringSystem
{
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
        if (!_mapSystem.TryGetTileRef(grid, floor, origin + direction * margin, out var tile) || tile.Tile.IsEmpty)
        {
            input = Vector2.Zero;
            steering.Status = SteeringStatus.NoPath;
            return 0;
        }
        var fires = Count<ESTileFireComponent>() > 0;
        var smoke = Count<SmokeComponent>() > 0;
        if (fires || smoke)
        {
            var squad = EntityManager.System<ExpeditionSquadSystem>();
            var here = _mapSystem.TileIndicesFor(grid, floor, xform.Coordinates);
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
        var now = _timing.CurTime;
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
}
