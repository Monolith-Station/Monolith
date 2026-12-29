using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.ArmoredVehicle; // Mono
using Content.Shared.Administration.Logs;
using Content.Shared.Damage.Components;
using Content.Shared.Database;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Containers;
using Robust.Shared.Map; // Mono
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;

namespace Content.Shared.Weapons.Hitscan.Systems;

public sealed partial class HitscanBasicRaycastSystem : EntitySystem
{
    [Dependency] private ArmoredVehicleSystem _vehicle = default!; // Mono
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private ISharedAdminLogManager _log = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HitscanBasicRaycastComponent, HitscanTraceEvent>(OnHitscanFired);
    }

    private void OnHitscanFired(Entity<HitscanBasicRaycastComponent> ent, ref HitscanTraceEvent args)
    {
        // Mono Start
        var shot = CompOrNull<HitscanBasicDamageComponent>(ent);
        var trace = TraceSegment(ent.Comp, args, shot);
        FireSegment(ent, ref trace);
        if (!trace.ToOpening || trace.Canceled || args.ZDestination is not { } destination)
            return;

        var continuation = TraceSegment(ent.Comp, args, shot, destination);
        FireSegment(ent, ref continuation);
    }

    public HitscanRaycastFiredEvent TraceSegment(HitscanBasicRaycastComponent raycast, HitscanTraceEvent args,
        HitscanBasicDamageComponent? shot, MapCoordinates? opening = null)
    {
        var origin = _transform.ToMapCoordinates(args.FromCoordinates);
        var firstLength = args.SegmentLength(origin.Position, raycast.MaxDistance);
        var length = opening == null ? firstLength : raycast.MaxDistance - firstLength;
        var start = opening ?? origin;
        var shooter = args.Shooter ?? args.Gun;
        var ray = new CollisionRay(start.Position, args.ShotDirection, (int) raycast.CollisionMask);
        var rayCastResults = _physics.IntersectRay(start.MapId, ray, length, shooter, false);
        // Mono End

        var target = args.Target;
        // If you are in a container, use the raycast result
        // Otherwise:
        //  1.) Hit the first entity that you targeted.
        //  2.) Hit the first entity that doesn't require you to aim at it specifically to be hit.
        // Mono: 3.) The entity must not be a ship shield unless the hitscan specifically doesn't ignore them AND the shield isn't on the same grid as the laser gun
        // Mono Start
        var contained = _container.IsEntityOrParentInContainer(shooter);

        var trace = new HitscanRaycastFiredEvent
        {
            FromCoordinates = opening != null ? _transform.ToCoordinates(start) : args.FromCoordinates,
            ShotDirection = args.ShotDirection,
            Gun = args.Gun,
            Shooter = args.Shooter,
            HitEntities = [],
            DistanceTried = length,
            PredictedVisuals = args.PredictedVisuals,
            FromOpening = opening != null,
            OtherSide = opening != null ? origin
                : firstLength < raycast.MaxDistance ? args.ZDestination : null,
        };

        foreach (var hit in rayCastResults)
        {
            var uid = hit.HitEntity;
            if (!contained && uid != target && CompOrNull<RequireProjectileTargetComponent>(uid)?.Active == true)
                continue;
            if (!contained && HasComp<ShipShieldComponent>(uid) &&
                (raycast.IgnoreShields || Transform(shooter).GridUid == Transform(uid).GridUid))
                continue;

            if (!trace.HitEntities.Add(uid) || TryComp<ArmoredHullComponent>(uid, out var hull) && _vehicle.CanPenetrate(hull, shot))
                continue;

            trace.DistanceTried = hit.Distance;
            if (opening == null)
                trace.OtherSide = null;
            break;
        }

        return trace;
    }

    private void FireSegment(EntityUid hitscan, ref HitscanRaycastFiredEvent trace)
    {
        foreach (var target in trace.HitEntities)
        {
            _log.Add(LogType.HitScanHit,
                $"{ToPrettyString(trace.Shooter ?? trace.Gun):user} hit {ToPrettyString(target):target}"
                + $" using {ToPrettyString(trace.Gun):entity}.");
        }

        RaiseLocalEvent(hitscan, ref trace);
    }
    // Mono End
}
