using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._Mono.Weapons.Ranged.Systems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Pose = Robust.Shared.Physics.Transform;

namespace Content.Server.Projectiles;

public sealed partial class ProjectileSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private ProjectileGridPhaseSystem _phase = default!;
    [Dependency] private EntityQuery<ProjectileGridPhaseComponent> _phaseQuery;
    [Dependency] private EntityQuery<RequireProjectileTargetComponent> _targetQuery;
    [Dependency] private RequireProjectileTargetSystem _targeting = default!;

    private List<(EntityUid Uid, ProjectileComponent Projectile, TransformComponent Xform, Fixture Fixture, MapCoordinates Start)> _shots = new();
    private List<(EntityUid Uid, MapGridComponent Grid, TransformComponent Xform, Pose Start)> _gridStarts = new();
    private Dictionary<EntityUid, (Pose Before, Pose After)> _gridMotion = new();
    private Dictionary<MapId, float> _mapDrift = new();
    private Dictionary<EntityUid, (TransformComponent Xform, MapCoordinates Start)> _hardShots = new();
    private Dictionary<MapId, float> _shotDrift = new();
    private HashSet<FixtureProxy> _candidates = new();

    private void BeforeSolve(ref PhysicsUpdateBeforeSolveEvent ev)
    {
        _shots.Clear();
        _gridStarts.Clear();
        _gridMotion.Clear();
        _mapDrift.Clear();
        _hardShots.Clear();
        _shotDrift.Clear();
        if (ev.DeltaTime <= 0)
            return;

        var query = EntityQueryEnumerator<ProjectileComponent, PhysicsComponent, TransformComponent, FixturesComponent>();
        while (query.MoveNext(out var uid, out var projectile, out var body, out var xform, out var fixtures))
        {
            if (projectile.ProjectileSpent || !body.Awake || !body.CanCollide ||
                projectile is { OnlyCollideWhenShot: true, Weapon: null } || EntityManager.IsQueuedForDeletion(uid) ||
                !fixtures.Fixtures.TryGetValue(ProjectileFixture, out var fixture))
                continue;

            var start = _transformSystem.GetMapCoordinates(xform);
            if (projectile.LaunchOffset != Vector2.Zero)
            {
                var end = start.Position + projectile.LaunchOffset;
                projectile.LaunchOffset = Vector2.Zero;
                var position = Sweep(uid, projectile, xform, fixture, start, end, 0f);
                _transformSystem.SetWorldPosition((uid, xform), position);
                start = new MapCoordinates(position, xform.MapID);
            }

            _shots.Add((uid, projectile, xform, fixture, start));
            if (body.Hard)
                _hardShots.Add(uid, (xform, start));
            _mapDrift.TryAdd(start.MapId, 0f);
        }

        if (_shots.Count == 0)
            return;

        var grids = EntityQueryEnumerator<MapGridComponent, PhysicsComponent, TransformComponent>();
        while (grids.MoveNext(out var grid, out var mapGrid, out var body, out var xform))
        {
            if (body.Awake && _mapDrift.ContainsKey(xform.MapID))
                _gridStarts.Add((grid, mapGrid, xform, _physics.GetPhysicsTransform(grid, xform)));
        }
    }

    private void AfterSolve(ref PhysicsUpdateAfterSolveEvent ev)
    {
        foreach (var (grid, mapGrid, xform, before) in _gridStarts)
        {
            if (mapGrid.Deleted || xform.Deleted)
                continue;

            var after = _physics.GetPhysicsTransform(grid, xform);
            var drift = Vector2.Distance(before.Position, after.Position);
            var rotation = new Vector2(after.Quaternion2D.C - before.Quaternion2D.C, after.Quaternion2D.S - before.Quaternion2D.S);
            if (rotation != Vector2.Zero)
            {
                var bounds = mapGrid.LocalAABB;
                var radius = Vector2.Max(Vector2.Abs(bounds.BottomLeft), Vector2.Abs(bounds.TopRight)).Length();
                drift += radius * rotation.Length();
            }

            if (drift == 0)
                continue;

            _gridMotion.Add(grid, (before, after));
            if (drift > _mapDrift.GetValueOrDefault(xform.MapID))
                _mapDrift[xform.MapID] = drift;
        }

        foreach (var (xform, start) in _hardShots.Values)
        {
            if (xform.Deleted || xform.MapID != start.MapId)
                continue;

            var drift = Vector2.Distance(start.Position, _transformSystem.GetWorldPosition(xform));
            if (drift > _shotDrift.GetValueOrDefault(start.MapId))
                _shotDrift[start.MapId] = drift;
        }

        foreach (var (uid, projectile, xform, fixture, start) in _shots)
        {
            if (projectile.ProjectileSpent || projectile.Deleted || xform.Deleted || xform.MapID != start.MapId ||
                EntityManager.IsQueuedForDeletion(uid))
                continue;

            var end = _transformSystem.GetWorldPosition(xform);
            var position = Sweep(uid, projectile, xform, fixture, start, end, ev.DeltaTime);
            if (position != end)
                _transformSystem.SetWorldPosition((uid, xform), position);
        }
    }

    private Vector2 Sweep(EntityUid uid, ProjectileComponent projectile, TransformComponent xform, Fixture fixture,
        MapCoordinates start, Vector2 end, float stepTime)
    {
        var pose = _physics.GetPhysicsTransform(uid, xform);
        pose.Position = end;
        var bounds = fixture.Shape.ComputeAABB(pose, 0);
        var drift = _mapDrift.GetValueOrDefault(start.MapId);
        var shotDrift = _shotDrift.GetValueOrDefault(start.MapId);
        var launch = stepTime == 0f;
        if (!launch && !ShouldRaycastProjectile(Vector2.Distance(start.Position, end) + MathF.Max(drift, shotDrift), stepTime, bounds))
            return end;

        var swept = bounds.Union(bounds.Translated(start.Position - end));
        var filter = new QueryFilter { LayerBits = fixture.CollisionLayer, MaskBits = fixture.CollisionMask };
        _candidates.Clear();
        if (shotDrift > drift)
        {
            filter.Flags = QueryFlags.Dynamic;
            _lookup.GetFixturesIntersecting(start.MapId, swept.Enlarged(shotDrift),
                _candidates, new FixtureQueryArgs(filter, Approximate: true));
            filter.Flags = QueryFlags.Static;
        }
        _lookup.GetFixturesIntersecting(start.MapId, swept.Enlarged(drift),
            _candidates, new FixtureQueryArgs(filter, Approximate: true));

        var phase = _phaseQuery.CompOrNull(uid);
        var earliest = 1f;
        var position = end;
        foreach (var other in _candidates)
        {
            if (other.Entity == uid || projectile.IgnoreShooter && (other.Entity == projectile.Shooter || other.Entity == projectile.Weapon) ||
                phase != null && _phase.ShouldPhase(phase, other.Entity) || EntityManager.IsQueuedForDeletion(other.Entity))
                continue;

            var target = _physics.GetPhysicsTransform(other.Entity, other.Xform);
            var origin = start.Position;
            if (!launch && _hardShots.TryGetValue(other.Entity, out var moving) && moving.Start.MapId == start.MapId)
                origin += target.Position - moving.Start.Position;
            else if (other.Xform.GridUid is { } grid && _gridMotion.TryGetValue(grid, out var motion))
                origin = Pose.Mul(motion.After, Pose.MulT(motion.Before, origin));

            var delta = end - origin;
            pose.Position = origin;
            if (!TrySweep(fixture.Shape, pose, other.Fixture.Shape, target, delta, out var enter, out var exit) ||
                enter >= earliest || enter <= 0 && !launch ||
                _targetQuery.TryComp(other.Entity, out var required) && _targeting.ShouldPassThrough((other.Entity, required), (uid, projectile)))
                continue;

            if (enter <= 0)
                return origin;

            earliest = enter;
            var inset = MathF.Min((exit - enter) * 0.5f, PhysicsConstants.LinearSlop / delta.Length());
            position = origin + delta * (enter + inset);
        }
        _candidates.Clear();
        return position;
    }

    private static bool TrySweep(IPhysShape shot, Pose start, IPhysShape target, Pose other, Vector2 delta,
        out float enter, out float exit)
    {
        enter = float.NegativeInfinity;
        exit = 1f;
        Span<Vector2> a = stackalloc Vector2[PhysicsConstants.MaxPolygonVertices];
        Span<Vector2> b = stackalloc Vector2[PhysicsConstants.MaxPolygonVertices];
        start.Position -= other.Position;
        other.Position = Vector2.Zero;
        a = a[..GetPoints(shot, start, a)];
        b = b[..GetPoints(target, other, b)];
        if (a.IsEmpty || b.IsEmpty)
            return false;

        var radius = shot.Radius + target.Radius;
        if (a.Length > 1 && b.Length > 1)
            radius *= 0.5f;

        if (!ClipFaces(a, b, -delta, radius, ref enter, ref exit) ||
            !ClipFaces(b, a, delta, radius, ref enter, ref exit))
            return false;

        if (a.Length == 1)
            return ClipCorner(a[0], b, delta, radius, ref enter, ref exit);
        if (b.Length == 1)
            return ClipCorner(b[0], a, -delta, radius, ref enter, ref exit);
        return true;
    }

    private static int GetPoints(IPhysShape shape, Pose pose, Span<Vector2> points)
    {
        if (shape is PhysShapeCircle circle)
        {
            points[0] = Pose.Mul(pose, circle.Position);
            return 1;
        }

        if (shape is not PolygonShape polygon)
            return 0;

        for (var i = 0; i < polygon.VertexCount; i++)
            points[i] = Pose.Mul(pose, polygon.Vertices[i]);
        return polygon.VertexCount;
    }

    private static bool ClipFaces(ReadOnlySpan<Vector2> faces, ReadOnlySpan<Vector2> points, Vector2 delta,
        float radius, ref float enter, ref float exit)
    {
        if (faces.Length == 1)
            return true;

        var previous = faces[^1];
        foreach (var vertex in faces)
        {
            var edge = vertex - previous;
            previous = vertex;
            var normal = new Vector2(edge.Y, -edge.X);
            var distance = float.PositiveInfinity;
            foreach (var point in points)
                distance = MathF.Min(distance, Vector2.Dot(normal, point - vertex));
            distance -= radius * edge.Length();
            var approach = -Vector2.Dot(normal, delta);
            if (approach > 0)
                enter = MathF.Max(enter, distance / approach);
            else if (approach < 0)
                exit = MathF.Min(exit, distance / approach);
            else if (distance > 0)
                return false;

            if (exit < 0 || enter > exit)
                return false;
        }
        return true;
    }

    private static bool ClipCorner(Vector2 center, ReadOnlySpan<Vector2> points, Vector2 delta, float radius,
        ref float enter, ref float exit)
    {
        var atEntry = center + delta * MathF.Max(enter, 0);
        for (var i = 0; i < points.Length; i++)
        {
            var vertex = points[i];
            var offset = atEntry - vertex;
            if (Vector2.Dot(offset, points[(i + 1) % points.Length] - vertex) > 0 ||
                Vector2.Dot(offset, points[(i + points.Length - 1) % points.Length] - vertex) > 0)
                continue;

            var relative = center - vertex;
            var a = delta.LengthSquared();
            var b = Vector2.Dot(relative, delta);
            var c = relative.LengthSquared() - radius * radius;
            if (a == 0)
                return c <= 0;

            var d = b * b - a * c;
            if (d < 0)
                return false;

            var root = MathF.Sqrt(d);
            enter = MathF.Max(enter, (-b - root) / a);
            exit = MathF.Min(exit, (-b + root) / a);
            return enter <= exit && exit >= 0;
        }
        return true;
    }
}
