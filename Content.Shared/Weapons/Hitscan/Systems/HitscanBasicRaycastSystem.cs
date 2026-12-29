using System.Linq;
using Content.Shared._Crescent.ShipShields;
using Content.Shared.Administration.Logs;
using Content.Shared.Damage.Components;
using Content.Shared.Database;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Containers;
using Robust.Shared.Map; // Mono
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Utility;

namespace Content.Shared.Weapons.Hitscan.Systems;

public sealed partial class HitscanBasicRaycastSystem : EntitySystem
{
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
        var start = _transform.ToMapCoordinates(args.FromCoordinates);
        var length = args.SegmentLength(start.Position, ent.Comp.MaxDistance);
        var remaining = ent.Comp.MaxDistance - length;
        if (TraceSegment(ent, args, start, length, false, remaining > 0f) && args.ZDestination is { } destination)
            TraceSegment(ent, args, destination, remaining, true, false);
    }

    private bool TraceSegment(Entity<HitscanBasicRaycastComponent> ent, HitscanTraceEvent args,
        MapCoordinates start, float length, bool fromOpening, bool toOpening)
    {
        var shooter = args.Shooter ?? args.Gun;
        var ray = new CollisionRay(start.Position, args.ShotDirection, (int) ent.Comp.CollisionMask);
        var rayCastResults = _physics.IntersectRay(start.MapId, ray, length, shooter, false);
        // Mono End

        var target = args.Target;
        // If you are in a container, use the raycast result
        // Otherwise:
        //  1.) Hit the first entity that you targeted.
        //  2.) Hit the first entity that doesn't require you to aim at it specifically to be hit.
        // Mono: 3.) The entity must not be a ship shield unless the hitscan specifically doesn't ignore them AND the shield isn't on the same grid as the laser gun
        var result = _container.IsEntityOrParentInContainer(shooter)
            ? rayCastResults.FirstOrNull()
            : rayCastResults.FirstOrNull(hit => (hit.HitEntity == target
                                                || CompOrNull<RequireProjectileTargetComponent>(hit.HitEntity)?.Active != true) // Mono: added parentheses
                                                && (!HasComp<ShipShieldComponent>(hit.HitEntity) || !ent.Comp.IgnoreShields && Transform(shooter).GridUid != Transform(hit.HitEntity).GridUid)); // Mono

        var trace = new HitscanRaycastFiredEvent
        {
            FromCoordinates = fromOpening ? _transform.ToCoordinates(start) : args.FromCoordinates, // Mono
            ShotDirection = args.ShotDirection,
            Gun = args.Gun,
            Shooter = args.Shooter,
            HitEntities = [], // Mono
            // Mono Start
            DistanceTried = result?.Distance ?? length,
            FromOpening = fromOpening,
            OtherSide = fromOpening ? _transform.ToMapCoordinates(args.FromCoordinates)
                : toOpening && result == null ? args.ZDestination : null,
            // Mono End
        };

        if (result?.HitEntity != null) // Mono
        {
            trace.HitEntities.Add(result.Value.HitEntity);

            _log.Add(LogType.HitScanHit,
                $"{ToPrettyString(shooter):user} hit {ToPrettyString(result.Value.HitEntity):target}"
                + $" using {ToPrettyString(args.Gun):entity}.");
        }

        RaiseLocalEvent(ent, ref trace);
        return trace.ToOpening && !trace.Canceled; // Mono
    }
}
