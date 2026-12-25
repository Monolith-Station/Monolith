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
        if (!_districtFlights.TryGetValue(ship, out var flight) || flight.Bounds != null)
            return false;

        if (!FindDistrictLanding(ship, Comp<MapGridComponent>(ship), flight, null, out var target))
            return true;

        ftl.TargetCoordinates = target;
        return false;
    }

    internal bool CheckDistrictLanding(EntityUid ship, FTLComponent ftl)
    {
        if (!_districtFlights.TryGetValue(ship, out var flight))
            return true;

        var grid = Comp<MapGridComponent>(ship);
        if ((flight.Returning || flight.District.Deadline > _timing.CurTime) &&
            !TerminatingOrDeleted(flight.Target) && !EntityManager.IsQueuedForDeletion(flight.Target) &&
            FindDistrictLanding(ship, grid, flight, ftl.VisualizerEntity, out var target))
        {
            ftl.TargetCoordinates = target;
            return true;
        }

        if (!_mapSystem.TryGetMap(_gameTicker.DefaultMap, out var home) || TerminatingOrDeleted(home.Value) ||
            flight.Returning && flight.Target == home.Value)
            return false;
        flight.Target = home.Value;
        flight.Returning = true;
        flight.Bounds = null;
        flight.Lane = _random.Next(flight.District.Settings.Lanes) * 2;
        if (!FindDistrictLanding(ship, grid, flight, ftl.VisualizerEntity, out var fallback))
            return false;

        ftl.TargetCoordinates = fallback;
        return true;
    }

    private bool FindDistrictLanding(EntityUid ship, MapGridComponent grid, DistrictFlight flight, EntityUid? visualizer,
        out EntityCoordinates target)
    {
        target = default;
        var map = flight.Target;
        if (!TryComp<MapComponent>(map, out var world) || world.MapPaused || EntityManager.IsQueuedForDeletion(map))
            return false;

        var district = flight.District;
        var settings = district.Settings;
        var extent = grid.LocalAABB.Size.Length() / 2 + settings.Clearance;
        var radius = flight.Returning ? settings.ReturnDistance : district.Radius + extent;
        var center = flight.Returning ? Vector2.Zero : district.Center;
        TryComp<PlanetMapBorderComponent>(map, out var border);
        if (flight.Returning && border != null && radius + extent + border.Offset.Length() >= border.Radius)
        {
            center = border.Offset;
            radius = MathF.Min(radius, border.Radius - extent - settings.Clearance);
            if (radius <= 0f)
                return false;
        }
        TryComp<MapGridComponent>(map, out var ground);
        var lanes = flight.Returning ? settings.Lanes * 2 : settings.Lanes;
        for (var i = 0; i < lanes; i++)
        {
            var lane = (flight.Lane + i) % lanes;
            var angle = MathF.Tau * lane / lanes;
            var point = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            if (border != null && Vector2.Distance(point, border.Offset) + extent >= border.Radius)
                continue;
            var offset = point - grid.LocalAABB.Center;
            var bounds = grid.LocalAABB.Translated(offset).Enlarged(settings.Clearance);
            if (!LandingClear(bounds))
                continue;
            target = new EntityCoordinates(map, offset);
            flight.Bounds = bounds;
            flight.Lane = lane;
            return true;
        }
        return false;

        bool LandingClear(Box2 bounds)
        {
            foreach (var (other, trip) in _districtFlights)
            {
                if (other != ship && trip.Target == map && trip.Bounds is { } reserved && bounds.Intersects(reserved))
                    return false;
            }
            _landingGrids.Clear();
            _mapSystem.FindGridsIntersecting(world.MapId, bounds, ref _landingGrids);
            foreach (var other in _landingGrids)
            {
                if (other.Owner != map && other.Owner != ship)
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
