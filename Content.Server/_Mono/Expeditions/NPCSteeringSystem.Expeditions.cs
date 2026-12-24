using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Components;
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
        var direction = _mover.GetParentGridAngle(mover).RotateVec(Vector2.Normalize(input));
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var floor) ||
            !_mapSystem.TryGetTileRef(grid, floor, origin + direction * soldier.EdgeLookahead, out var tile) || tile.Tile.IsEmpty)
        {
            input = Vector2.Zero;
            steering.Status = SteeringStatus.NoPath;
            return 0;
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
