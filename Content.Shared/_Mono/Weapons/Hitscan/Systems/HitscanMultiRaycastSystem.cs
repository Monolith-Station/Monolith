using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared._Mono.Weapons;
using Content.Shared._Mono.Weapons.Hitscan.Components;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._Mono.Weapons.Hitscan.Systems;

public sealed partial class HitscanMultiRaycastSystem : EntitySystem
{
    [Dependency] private ArmoredVehicleSystem _vehicle = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ISharedAdminLogManager _log = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    [Dependency] private EntityQuery<PhysicsComponent> _physicQuery = default!;
    private HashSet<EntityUid> _hitEntities = [];

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HitscanMultiRaycastComponent, HitscanTraceEvent>(OnHitscanFired);
    }

    private void OnHitscanFired(Entity<HitscanMultiRaycastComponent> ent, ref HitscanTraceEvent args)
    {
        var start = _transform.ToMapCoordinates(args.FromCoordinates);
        var length = args.SegmentLength(start.Position, ent.Comp.MaxDistance);
        var remaining = ent.Comp.MaxDistance - length;
        var hitCount = 0;
        if (TraceSegment(ent, args, start, length, ref hitCount, false, remaining > 0f) && args.ZDestination is { } destination)
            TraceSegment(ent, args, destination, remaining, ref hitCount, true, false);
    }

    private bool TraceSegment(Entity<HitscanMultiRaycastComponent> ent, HitscanTraceEvent args,
        MapCoordinates start, float length, ref int hitCount, bool fromOpening, bool toOpening, int passes = 0)
    {
        var shooter = args.Shooter ?? args.Gun;
        var ray = new CollisionRay(start.Position, args.ShotDirection, (int) ent.Comp.CollisionMask);
        var rayCastResults = _physics.IntersectRay(start.MapId, ray, length, passes == 0 ? shooter : null, false);
        var latestDistance = length;
        var redirect = new RayRedirectEvent(start, args.ShotDirection);

        foreach (var result in rayCastResults)
        {
            RaiseLocalEvent(result.HitEntity, ref redirect);
            if (redirect.Redirect != null)
            {
                latestDistance = result.Distance;
                toOpening = false;
                break;
            }

            if (!_physicQuery.TryComp(result.HitEntity, out var phys) || !_hitEntities.Add(result.HitEntity))
                continue;

            latestDistance = result.Distance;

            hitCount++;

            var blocked = TryComp<ArmoredHullComponent>(result.HitEntity, out var hull)
                ? !_vehicle.CanPenetrate(hull, CompOrNull<HitscanBasicDamageComponent>(ent))
                : (phys.CollisionLayer & (int) ent.Comp.PierceCollisionMask) != 0;
            if (hitCount > ent.Comp.MaxPierce || blocked)
            {
                toOpening = false;
                break;
            }

            _log.Add(LogType.HitScanHit,
                $"{ToPrettyString(shooter):user} hit {ToPrettyString(result.HitEntity):target}"
                + $" using {ToPrettyString(args.Gun):entity}.");
        }

        var trace = new HitscanRaycastFiredEvent
        {
            FromCoordinates = fromOpening ? _transform.ToCoordinates(start) : args.FromCoordinates,
            ShotDirection = args.ShotDirection,
            Gun = args.Gun,
            Shooter = args.Shooter,
            HitEntities = _hitEntities,
            DistanceTried = toOpening ? length : latestDistance,
            FromOpening = fromOpening,
            Redirect = redirect.Redirect,
            OtherSide = redirect.Redirect?.Origin ?? (fromOpening ? _transform.ToMapCoordinates(args.FromCoordinates)
                : toOpening ? args.ZDestination : null),
        };

        RaiseLocalEvent(ent, ref trace);
        _hitEntities.Clear();
        if (trace.Redirect is not { } next)
            return trace.ToOpening && !trace.Canceled;

        if (!trace.Canceled && passes < RayRedirectEvent.MaxRedirects && length > latestDistance)
        {
            args.FromCoordinates = _transform.ToCoordinates(start);
            args.ShotDirection = next.Direction;
            TraceSegment(ent, args, next.Origin, length - latestDistance, ref hitCount, true, false, passes + 1);
        }
        return false;
    }
}
