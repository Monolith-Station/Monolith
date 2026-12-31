using System.Numerics;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.PlanetMap;
using Content.Shared.Body.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    [Dependency] private EntityLookupSystem _districtLookup = default!;

    [Dependency] private DockingSystem _districtDocking = default!;

    private sealed class DistrictFlight(EntityUid target, SharedDistrictComponent district, bool returning, int lane)
    {
        public EntityUid Target = target;
        public SharedDistrictComponent District = district;
        public bool Returning = returning;
        public int Lane = lane;
        public int Ring;
        public int SearchStep;
        public Box2? Bounds;
    }

    private Dictionary<EntityUid, DistrictFlight> _districtFlights = new();
    private List<Entity<MapGridComponent>> _landingGrids = new();
    private HashSet<EntityUid> _landingObjects = new();

    private bool ReturnDistrictShips(EntityUid map)
    {
        var pending = false;
        var ships = AllEntityQuery<ShuttleComponent, MapGridComponent, TransformComponent>();
        while (ships.MoveNext(out var uid, out var shuttle, out var grid, out var xform))
        {
            if (uid == map || xform.MapUid != map || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;

            pending = true;
            if (_districtFlights.ContainsKey(uid) || TryComp<FTLComponent>(uid, out var ftl) && ftl.State != FTLState.Cooldown)
                continue;

            if (!_mapSystem.TryGetMap(_gameTicker.DefaultMap, out var home) || TerminatingOrDeleted(home.Value) ||
                _mapSystem.IsPaused(home.Value) || EntityManager.IsQueuedForDeletion(home.Value))
                return true;

            _districtDocking.UndockDocks(uid);
            if (TryDistrictJump((uid, shuttle, grid), home.Value, true, out _, automatic: true))
                WarnDistrictCrew(uid, map);
        }
        return pending;
    }

    private bool TryDistrictJump(Entity<ShuttleComponent, MapGridComponent> ship, EntityUid destination,
        bool returning, out string error, bool automatic = false)
    {
        error = "expedition-district-unavailable";
        var xform = Transform(ship.Owner);
        if (!TryComp<SharedDistrictComponent>(returning ? xform.MapUid : destination, out var district) ||
            !HasComp<PhysicsComponent>(ship.Owner) || _districtFlights.ContainsKey(ship.Owner))
            return false;

        _landingObjects.Clear();
        _shuttle.GetAllDockedShuttlesIgnoringFTLLock(ship.Owner, _landingObjects);
        if (_landingObjects.Count > 1)
        {
            error = "expedition-district-docked";
            return false;
        }
        if (!returning)
        {
            var area = _transform.GetWorldMatrix(xform).TransformBox(ship.Comp2.LocalAABB).Enlarged(ShuttleFTLRange);
            _landingGrids.Clear();
            _mapSystem.FindGridsIntersecting(xform.MapID, area, ref _landingGrids);
            foreach (var other in _landingGrids)
            {
                if (other.Owner != ship.Owner && TryComp<PhysicsComponent>(other.Owner, out var body) &&
                    body.Mass >= ShuttleFTLMassThreshold)
                {
                    error = "shuttle-ftl-proximity";
                    return false;
                }
            }
        }

        var settings = district.Settings;
        var flight = new DistrictFlight(destination, district, returning, _random.Next(settings.Lanes) * (returning ? 2 : 1));
        if (!FindDistrictLanding(ship.Owner, ship.Comp2, flight, null, out var target))
        {
            if (!automatic || !returning)
            {
                error = "expedition-district-blocked";
                return false;
            }

            target = new EntityCoordinates(destination, Vector2.Zero);
        }

        var startup = settings.Startup;
        if (automatic)
        {
            if (TryComp<FTLComponent>(ship.Owner, out var ftl) && ftl.State == FTLState.Cooldown)
                RemComp<FTLComponent>(ship.Owner);
            startup = TimeSpan.FromTicks(Math.Clamp((district.Deadline - _timing.CurTime).Ticks, 0, startup.Ticks));
        }

        _districtFlights.Add(ship.Owner, flight);
        if (_shuttle.FTLToCoordinates(ship.Owner, ship.Comp1, target, Angle.Zero,
                (float) startup.TotalSeconds, (float) settings.Travel.TotalSeconds))
            return true;

        _districtFlights.Remove(ship.Owner);
        return false;
    }

    internal bool AwaitDistrictLane(EntityUid ship, FTLComponent ftl)
    {
        return _districtFlights.TryGetValue(ship, out var flight) && flight.Returning &&
            !TryDistrictReturnLanding(ship, ftl, flight);
    }

    internal bool CheckDistrictLanding(EntityUid ship, FTLComponent ftl)
    {
        if (!_districtFlights.TryGetValue(ship, out var flight))
            return true;

        if (!flight.Returning)
        {
            if (flight.District.Deadline > _timing.CurTime &&
                FindDistrictLanding(ship, Comp<MapGridComponent>(ship), flight, ftl.VisualizerEntity, out var target))
            {
                ftl.TargetCoordinates = target;
                return true;
            }

            flight.Returning = true;
            flight.Bounds = null;
            flight.Lane = _random.Next(flight.District.Settings.Lanes) * 2;
        }

        return TryDistrictReturnLanding(ship, ftl, flight);
    }

    private bool TryDistrictReturnLanding(EntityUid ship, FTLComponent ftl, DistrictFlight flight)
    {
        if (!_mapSystem.TryGetMap(_gameTicker.DefaultMap, out var home))
        {
            flight.Bounds = null;
            return false;
        }

        if (flight.Target != home.Value)
        {
            flight.Target = home.Value;
            flight.Bounds = null;
            flight.SearchStep = 0;
        }

        if (!FindDistrictLanding(ship, Comp<MapGridComponent>(ship), flight, ftl.VisualizerEntity, out var target))
            return false;

        ftl.TargetCoordinates = target;
        return true;
    }

    private bool FindDistrictLanding(EntityUid ship, MapGridComponent grid, DistrictFlight flight, EntityUid? visualizer,
        out EntityCoordinates target)
    {
        target = default;
        var hadReservation = flight.Bounds != null;
        flight.Bounds = null;
        var map = flight.Target;
        if (!TryComp<MapComponent>(map, out var world) || world.MapPaused || TerminatingOrDeleted(map) ||
            EntityManager.IsQueuedForDeletion(map))
            return false;

        var district = flight.District;
        var settings = district.Settings;
        var footprint = grid.LocalAABB.Enlarged(settings.Clearance);
        var extent = footprint.Size.Length() / 2f;
        var radius = flight.Returning ? settings.ReturnDistance : district.Radius + extent;
        if (!float.IsFinite(extent) || !float.IsFinite(radius) || radius <= 0f)
            return false;

        var center = flight.Returning ? Vector2.Zero : district.Center;
        TryComp<PlanetMapBorderComponent>(map, out var border);
        var borderRadius = border == null ? float.PositiveInfinity : border.Radius - extent;
        if (!(borderRadius > 0f))
            return false;

        var maxRadius = float.PositiveInfinity;
        if (flight.Returning && border != null)
        {
            var room = borderRadius - border.Offset.Length();
            if (radius >= room)
            {
                center = border.Offset;
                room = borderRadius;
            }

            maxRadius = room - MathF.Min(settings.Clearance, room / 2f);
            if (radius >= room)
                radius = maxRadius;
        }

        Span<float> radii = stackalloc float[6];
        var ringCount = 0;
        radii[ringCount++] = radius;
        if (flight.Returning)
        {
            var outer = MathF.Min(maxRadius, radius + MathF.Max(settings.ReturnDistance, extent * 2f));
            var middle = radius + (outer - radius) / 2f;
            if (middle > radius && middle < outer)
                radii[ringCount++] = middle;
            radii[ringCount++] = radius / 2f;
            if (outer > radius && float.IsFinite(outer))
                radii[ringCount++] = outer;
            radii[ringCount++] = radius / 4f;
            if (border == null && flight.SearchStep > 0)
            {
                var extra = outer + flight.SearchStep * MathF.Max(extent * 2f, radius / settings.Lanes);
                if (float.IsFinite(extra))
                    radii[ringCount++] = extra;
            }
        }

        TryComp<MapGridComponent>(map, out var ground);
        var mapMatrix = _transform.GetWorldMatrix(map);
        var lanes = flight.Returning ? settings.Lanes * 2 : settings.Lanes;
        var laneOffset = border == null ? 0f : flight.SearchStep % lanes / (float) lanes;
        var preferredRing = hadReservation ? flight.Ring : -1;
        var preferredLane = flight.Lane;
        if (preferredRing >= 0 && preferredRing < ringCount &&
            TryLane(radii[preferredRing], preferredRing, preferredLane, out target))
            return true;

        for (var ring = 0; ring < ringCount; ring++)
        {
            for (var i = 0; i < lanes; i++)
            {
                var lane = (preferredLane + i) % lanes;
                if (ring == preferredRing && lane == preferredLane)
                    continue;
                if (TryLane(radii[ring], ring, lane, out target))
                    return true;
            }
        }
        if (flight.Returning)
            flight.SearchStep++;
        return false;

        bool TryLane(float distance, int ring, int lane, out EntityCoordinates coordinates)
        {
            coordinates = default;
            var angle = MathF.Tau * (lane + laneOffset) / lanes;
            var (sin, cos) = MathF.SinCos(angle);
            var point = center + new Vector2(cos, sin) * distance;
            if (border != null && !(Vector2.DistanceSquared(point, border.Offset) < borderRadius * borderRadius))
                return false;

            var offset = point - grid.LocalAABB.Center;
            var bounds = footprint.Translated(offset);
            if (!LandingClear(bounds))
                return false;

            coordinates = new EntityCoordinates(map, offset);
            flight.Bounds = bounds;
            flight.Ring = ring;
            flight.Lane = lane;
            return true;
        }

        bool LandingClear(Box2 bounds)
        {
            foreach (var (other, trip) in _districtFlights)
            {
                if (other != ship && trip.Target == map && trip.Bounds is { } reserved && bounds.Intersects(reserved))
                    return false;
            }
            _landingGrids.Clear();
            _mapSystem.FindGridsIntersecting(world.MapId, mapMatrix.TransformBox(bounds), ref _landingGrids, includeMap: false);
            foreach (var other in _landingGrids)
            {
                if (other.Owner != ship)
                    return false;
            }
            _landingObjects.Clear();
            _districtLookup.GetLocalEntitiesIntersecting(map, bounds, _landingObjects, LookupFlags.Uncontained);
            foreach (var uid in _landingObjects)
            {
                if (uid == visualizer || uid == ship || TerminatingOrDeleted(uid))
                    continue;
                if (ground == null || HasComp<BodyComponent>(uid) || !_biome.IsDistrictTerrain(map, ground, uid))
                    return false;
            }
            return true;
        }
    }
}
