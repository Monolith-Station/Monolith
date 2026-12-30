using System.Numerics;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server._Mono.Sandbox;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Projectiles;
using Content.Shared._Mono.Sandbox;
using Content.Shared._Mono.Sensors;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;

namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem
{
    [Dependency] private RadarLockSystem _sandboxLocks = default!;
    [Dependency] private TargetSeekingSystem _sandboxSeeker = default!;
    [Dependency] private IRobustRandom _sandboxRandom = default!;
    private HashSet<SandboxFlight> _flights = new();

    internal bool HasSandboxLock(EntityUid host, EntityUid target)
    {
        if (!TryComp<FireControlGridComponent>(host, out var grid) ||
            !TryComp<FireControlServerComponent>(grid.ControllingServer, out var server) ||
            server.ConnectedGrid != host || !_power.IsPowered(grid.ControllingServer.Value))
            return false;
        foreach (var uid in server.Consoles)
        {
            if (TryComp<FireControlConsoleComponent>(uid, out var console) && console.LockedTarget == target &&
                console.LockQuality >= 0.2f && Transform(uid).GridUid == host && _power.IsPowered(uid) &&
                _sandboxLocks.HasGuidanceCapableRadar(host) && _sandboxLocks.CanLockFromGrid(host, target))
                return true;
        }
        return false;
    }

    internal bool MatchesSandboxCompany(SandboxFlight flight, EntityUid grid, bool identified)
    {
        if (flight.Plan.Company is not { } filter)
            return true;
        if (!identified && TryComp<GridSensorsComponent>(flight.Host, out var sensors) &&
            sensors.Contacts.TryGetValue(GetNetEntity(grid), out var contact) && contact.Level == DetectionLevel.Detected &&
            (contact.Flags & (SensorContactFlags.Lost | SensorContactFlags.Decoy)) == 0)
            identified = true;
        if (!identified || !_designations.TryGetValue(grid, out var designation) || designation == null)
            return !flight.Excluded.Contains(grid);
        if (!TryComp<CompanyComponent>(grid, out var company) || company.CompanyName.Id is null or "None" ||
            (company.CompanyName.Id == filter) != flight.Plan.ExcludeCompany)
        {
            flight.Excluded.Remove(grid);
            return true;
        }
        flight.Excluded.Add(grid);
        return false;
    }

    private void UpdateSandboxTracks()
    {
        _flights.Clear();
        var query = EntityQueryEnumerator<SandboxMissileComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var missile, out var transform))
        {
            if (missile.Flight is not { } flight || missile.Holding || !TryComp<TargetSeekingComponent>(uid, out var seeker))
                continue;
            if (flight.Offline)
            {
                missile.Tracking = false;
                _sandboxSeeker.SetSeekerTarget((uid, seeker), null);
                continue;
            }
            if (_flights.Add(flight))
            {
                flight.Contacts.Clear();
                flight.Excluded.Clear();
                flight.Targets.Clear();
                if (flight.Plan.Tracks.Length == 0)
                    Array.Clear(flight.Counts);
            }
            missile.Tracking = false;
            if (flight.Map != transform.MapID || missile.Mode == SandboxMode.Cursor ||
                !_gridsByMap.TryGetValue(flight.Map, out var grids))
            {
                _sandboxSeeker.SetSeekerTarget((uid, seeker), null);
                continue;
            }
            ScanSandbox(uid, missile, transform, flight, grids);
        }
        foreach (var flight in _flights)
            AssignSandboxTracks(flight);
        _flights.Clear();
    }

    private void ScanSandbox(EntityUid uid, SandboxMissileComponent missile, TransformComponent xform,
        SandboxFlight flight, List<EntityUid> grids)
    {
        var position = _xform.GetWorldPosition(xform);
        var heading = _xform.GetWorldRotation(xform);
        var hostLive = _gridMapId.GetValueOrDefault(flight.Host) == flight.Map &&
                       !HasComp<FTLComponent>(flight.Host) && TryComp<SandboxPlannerComponent>(flight.Console, out _) &&
                       Transform(flight.Console).GridUid == flight.Host && Transform(flight.Console).Anchored &&
                       _power.IsPowered(flight.Console);
        if (missile.Mode == SandboxMode.Passive && missile.Target is { } emitter &&
            _emissionsCache.GetValueOrDefault(emitter) <= 0f)
            missile.Mode = SandboxMode.Active;

        if (missile.Mode == SandboxMode.Active)
        {
            var bearing = (missile.Target == null ? flight.Aim : missile.LastPoint) - position;
            var chaff = _activeDecoys.Count != 0 && _chaff.GetActiveRadarMultiplier(uid, bearing.ToWorldAngle(), 0f) < 1f;
            if (chaff && !missile.Interference)
                missile.Blind = _sandboxRandom.Prob(missile.SeekerShutdownChance);
            if (!chaff)
                missile.Blind = false;
            missile.Interference = chaff;
            if (missile.Blind)
                return;
        }
        else if (missile.Mode == SandboxMode.SemiActive && !hostLive)
            return;

        foreach (var grid in grids)
        {
            if (grid == flight.Host || !_designations.TryGetValue(grid, out var designation) ||
                !TryComp<MapGridComponent>(grid, out var shape) || HasComp<FTLComponent>(grid))
                continue;
            var net = GetNetEntity(grid);
            var allowed = flight.Plan.Tracks.Length == 0;
            for (var i = 0; i < flight.Plan.Tracks.Length; i++)
            {
                if (flight.Plan.Tracks[i].Id != net)
                    continue;
                allowed = flight.Counts[i] > 0;
                break;
            }
            var center = _gridWorldPos[grid] + _gridWorldRot[grid].RotateVec(shape.LocalAABB.Center);
            var score = Vector2.DistanceSquared(flight.Aim, center);
            var candidate = allowed && (flight.Plan.Tracks.Length != 0 || missile.Mode != SandboxMode.Active ||
                grid == missile.Target || score <= missile.AcquisitionRadius * missile.AcquisitionRadius);
            var link = missile.Mode == SandboxMode.Active && flight.Plan.Link && hostLive;
            if (!candidate && !link)
                continue;
            var delta = center - position;
            var range = delta.Length();
            var radar = false;
            var identified = false;
            switch (missile.Mode)
            {
                case SandboxMode.SemiActive:
                    if (!HasSandboxLock(flight.Host, grid))
                        continue;
                    break;
                case SandboxMode.Passive:
                    if (!_emissionsCache.TryGetValue(grid, out var watts) || watts <= 0 ||
                        range > missile.PassiveSensitivity * MathF.Sqrt(watts / 1000f) * 10f)
                        continue;
                    break;
                case SandboxMode.Active:
                    if (Math.Abs(Angle.ShortestDistance(heading, delta.ToWorldAngle()).Degrees) > missile.ScanArc * 0.5f)
                        continue;
                    var radius = missile.ActiveSensitivity * GetAspectRcs(delta, range, _widthCache[grid], _heightCache[grid], _gridWorldRot[grid]);
                    if (range <= radius)
                    {
                        radius *= GetOcclusionRangeMul(position, center, range, _diagonalCache[grid], uid, grid, grids);
                        radar = range <= radius;
                        identified = range <= radius * ArsFirmPortion;
                    }
                    if (!radar && range > missile.InfraredSensitivity * MathF.Sqrt(_thermalCache.GetValueOrDefault(grid)))
                        continue;
                    break;
                default:
                    continue;
            }
            if (link && radar && TryComp<GridSensorsComponent>(flight.Host, out var sensors) &&
                (!sensors.Contacts.TryGetValue(net, out var old) || (old.Flags & SensorContactFlags.Lost) != 0))
            {
                sensors.Contacts[net] = new SensorContact
                {
                    TargetGrid = net,
                    WorldPosition = center,
                    Range = Vector2.Distance(_gridWorldPos[flight.Host], center),
                    Flags = SensorContactFlags.Datalink,
                    Level = DetectionLevel.PartialDetected,
                    LastSeen = _timing.CurTime,
                    Designation = _detection.IsIffInRange(grid, flight.Host) ? designation : null,
                };
            }
            if (!candidate || !MatchesSandboxCompany(flight, grid, identified) || flight.Contacts.ContainsKey(grid) ||
                missile.Mode == SandboxMode.Active && flight.Plan.Tracks.Length == 0 && !HasComp<ShuttleComponent>(grid) &&
                !_emissionsCache.ContainsKey(grid) && grid != missile.Target)
                continue;
            var velocity = TryComp<PhysicsComponent>(grid, out var physics) ? physics.LinearVelocity : Vector2.Zero;
            flight.Contacts[grid] = new SandboxReturn(center, velocity, MathF.Min(_widthCache[grid], _heightCache[grid]), score);
            var index = 0;
            while (index < flight.Targets.Count && flight.Contacts[flight.Targets[index]].Score <= score)
                index++;
            if (index >= SandboxPlan.MaxSalvo)
                continue;
            flight.Targets.Insert(index, grid);
            if (flight.Targets.Count > SandboxPlan.MaxSalvo)
                flight.Targets.RemoveAt(SandboxPlan.MaxSalvo);
        }
    }

    private void AssignSandboxTracks(SandboxFlight flight)
    {
        if (flight.Excluded.Count > 0)
        {
            for (var i = flight.Targets.Count - 1; i >= 0; i--)
            {
                if (flight.Excluded.Contains(flight.Targets[i]))
                    flight.Targets.RemoveAt(i);
            }
        }
        flight.Rally = null;
        if (!flight.Split && flight.Members.Count > 1 && flight.Targets.Count > 0)
        {
            var center = Vector2.Zero;
            var count = Math.Min(flight.Members.Count, flight.Targets.Count);
            for (var i = 0; i < count; i++)
                center += flight.Contacts[flight.Targets[i]].Position;
            flight.Rally = center / count;
        }
        foreach (var uid in flight.Members)
        {
            if (!TryComp<SandboxMissileComponent>(uid, out var missile) || missile.Holding ||
                !TryComp<TargetSeekingComponent>(uid, out var seeker))
                continue;
            if (missile.Target is { } previous && flight.Plan.Company != null &&
                (!Exists(previous) || !MatchesSandboxCompany(flight, previous, false)))
            {
                missile.Target = null;
                missile.Spread = 0;
            }
            EntityUid? alert = null;
            if (missile.Mode != SandboxMode.Cursor && !missile.Blind && flight.Targets.Count > 0 && Transform(uid).MapID == flight.Map &&
                (missile.Released || !flight.Plan.Loiter && missile.Waypoint >= flight.Plan.Route.Length))
            {
                var index = -1;
                for (var i = 0; i < flight.Targets.Count; i++)
                {
                    if (flight.Plan.Tracks.Length != 0 && missile.Assigned != flight.Targets[i])
                        continue;
                    if (missile.Mode == SandboxMode.Passive && !_emissionsCache.ContainsKey(flight.Targets[i]))
                        continue;
                    if (index < 0 || flight.Counts[i] < flight.Counts[index] ||
                        flight.Counts[i] == flight.Counts[index] && flight.Targets[i] == missile.Target)
                        index = i;
                }
                if (index < 0)
                {
                    _sandboxSeeker.SetSeekerTarget((uid, seeker), null);
                    continue;
                }
                var target = flight.Targets[index];
                var contact = flight.Contacts[target];
                var rank = missile.Rank;
                var count = missile.GroupSize;
                if (flight.Plan.Tracks.Length == 0)
                {
                    rank = flight.Counts[index]++;
                    count = (flight.Members.Count + flight.Targets.Count - 1) / flight.Targets.Count;
                }
                missile.Target = target;
                missile.LastPoint = contact.Position;
                missile.LastVelocity = contact.Velocity;
                missile.LastSeen = _timing.CurTime;
                missile.Tracking = true;
                missile.Spread = (rank - (count - 1) * 0.5f) * contact.Width * 0.7f / count;
                if (missile.Mode != SandboxMode.Passive)
                    alert = target;
            }
            _sandboxSeeker.SetSeekerTarget((uid, seeker), alert);
        }
    }
}
