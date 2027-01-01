using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSpawnSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<ArmoredVehicleSpawnComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var point, out var xform))
        {
            if (point.NextCheck > now || LifeStage(uid) != EntityLifeStage.MapInitialized || !xform.Anchored)
                continue;

            point.NextCheck = now + point.CheckInterval;
            if (point.Active is { } active)
            {
                if (TerminatingOrDeleted(active) || !TryComp<ArmoredVehicleComponent>(active, out var hull))
                {
                    point.Active = null;
                    point.AbandonedAt = null;
                    point.RespawnAt = now + point.RespawnDelay;
                    continue;
                }

                if (_transform.GetMapCoordinates(uid).InRange(_transform.GetMapCoordinates(active), point.HomeRadius) ||
                    hull.Interior is { } cabin && !TerminatingOrDeleted(cabin) && HasCrew(cabin))
                {
                    point.AbandonedAt = null;
                    continue;
                }

                point.AbandonedAt ??= now + point.AbandonDelay;
                if (point.AbandonedAt > now)
                    continue;
            }

            if (point.RespawnAt > now || !PadClear(uid, point))
                continue;

            if (point.Active is { } abandoned)
                QueueDel(abandoned);

            point.Active = SpawnAttachedTo(point.Vehicle, xform.Coordinates, rotation: xform.LocalRotation);
            point.RespawnAt = null;
            point.AbandonedAt = null;
        }
    }

    private bool HasCrew(EntityUid parent)
    {
        var children = Transform(parent).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (TryComp<MobStateComponent>(child, out var mob) && mob.CurrentState != MobState.Dead || HasCrew(child))
                return true;
        }
        return false;
    }

    private bool PadClear(EntityUid uid, ArmoredVehicleSpawnComponent point)
    {
        var origin = _transform.GetMapCoordinates(uid);
        var bounds = new Box2Rotated(Box2.CenteredAround(origin.Position, point.Clearance),
            _transform.GetWorldRotation(uid), origin.Position);
        var clear = true;
        foreach (var other in _lookup.GetEntitiesIntersecting(origin.MapId, bounds, LookupFlags.Dynamic | LookupFlags.Static))
        {
            if (HasComp<MobStateComponent>(other) || HasComp<ArmoredVehicleComponent>(other))
                return false;

            if (TryComp<VehicleWreckComponent>(other, out var wreck))
            {
                if (wreck.Crew is { Count: > 0 })
                    return false;

                QueueDel(other);
                clear = false;
            }
            else if (TryComp<PhysicsComponent>(other, out var body) && (body.CollisionLayer & (int) CollisionGroup.MobMask) != 0)
                return false;
        }
        return clear;
    }
}
