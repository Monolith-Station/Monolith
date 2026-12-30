using System.Linq;
using System.Numerics;
using Content.Server.Gatherable.Components;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.Drill;
using Content.Shared.Mining.Components;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;

namespace Content.Server._Mono.Drill;

public sealed partial class ProspectingSystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedShuttleSystem _shuttles = default!;
    [Dependency] private DetectionSystem _detection = default!;

    private bool Visible(EntityUid grid, EntityUid console)
    {
        return !TerminatingOrDeleted(grid) && !EntityManager.IsQueuedForDeletion(grid) &&
               _shuttles.CanDraw(grid) && _detection.IsGridDetected(grid, console) == DetectionLevel.Detected;
    }

    private Vector2 LocalOrigin(ActiveSurveyComponent survey, EntityUid grid)
    {
        return Vector2.Transform(_transform.ToMapCoordinates(survey.Origin).Position, _transform.GetInvWorldMatrix(grid));
    }

    private static bool InRange(ProspectPocket pocket, Vector2 origin, float range)
    {
        return Vector2.DistanceSquared(pocket.Support.Position, origin) <= range * range;
    }

    private SurveyContact[] Scan(ActiveSurveyComponent survey, ProspectingConsoleComponent console)
    {
        var origin = _transform.ToMapCoordinates(survey.Origin);
        var bow = _transform.GetWorldRotation(survey.Drill ?? survey.Ship).RotateVec(Vector2.UnitY);
        var grids = new List<Entity<MapGridComponent>>();
        var bounds = Box2.CenteredAround(origin.Position, new Vector2(console.Range * 2));
        _maps.FindGridsIntersecting(origin.MapId, bounds, ref grids, approx: true, includeMap: false);

        var contacts = new List<SurveyContact>();
        var face = new List<ProspectRock>();
        var best = float.NegativeInfinity;
        foreach (var (grid, tiles) in grids)
        {
            if (grid == survey.Ship || !HasComp<ProspectableAsteroidComponent>(grid) || !Visible(grid, survey.Console))
                continue;

            var offset = Vector2.Transform(tiles.LocalAABB.Center, _transform.GetWorldMatrix(grid)) - origin.Position;
            var axis = offset.LengthSquared() > 0.001f ? Vector2.Normalize(offset) : bow;
            var alignment = Vector2.Dot(bow, axis);
            var net = GetNetEntity(grid);
            var selected = survey.Target is { } target ? target == net : alignment > best;
            if (TraceFace(grid, origin, axis, console.Range, null, selected ? face : null, survey.Ship) is not { } contact)
                continue;

            contacts.Add(contact);
            if (selected)
            {
                survey.Grid = grid;
                best = alignment;
            }
        }

        if (survey.Grid != EntityUid.Invalid)
            ReadFace(survey, console, face);

        contacts.Sort(static (a, b) => a.Bearing.CompareTo(b.Bearing));
        return contacts.ToArray();
    }

    private SurveyContact? TraceFace(EntityUid grid, MapCoordinates origin, Vector2 axis, float range,
        EntityUid? ignore, List<ProspectRock>? face, EntityUid? ship = null)
    {
        var transforms = GetEntityQuery<TransformComponent>();
        var side = new Vector2(axis.Y, -axis.X);
        SurveyContact? contact = null;
        for (var i = 0; i <= range * 2; i++)
        {
            var lateral = i % 2 == 0 ? i / 2 : -(i + 1) / 2;
            var direction = Vector2.Normalize(axis * range + side * lateral);
            var ray = new CollisionRay(origin.Position, direction, (int) CollisionGroup.Impassable);
            var hits = ship is { } source
                ? _physics.IntersectRayWithPredicate(origin.MapId, ray, (source, transforms),
                    static (uid, state) => uid == state.source ||
                        state.transforms.TryGetComponent(uid, out var transform) && transform.GridUid == state.source,
                    range, false)
                : _physics.IntersectRay(origin.MapId, ray, range, ignore, false);
            var hit = hits.FirstOrDefault();
            if (!transforms.TryGetComponent(hit.HitEntity, out var xform) || xform.ParentUid != grid ||
                !xform.Anchored || !HasComp<GatherableComponent>(hit.HitEntity))
                continue;

            if (contact == null)
            {
                var degrees = MathF.Atan2(direction.X, direction.Y) * 180f / MathF.PI;
                var bearing = (ushort) (((int) MathF.Round(degrees) + 360) % 360);
                contact = new SurveyContact(GetNetEntity(grid), bearing, hit.Distance);
                face?.Clear();
            }
            if (face == null)
                break;

            var rock = new ProspectRock(hit.HitEntity, xform.LocalPosition);
            if (!face.Contains(rock))
                face.Add(rock);
        }
        return contact;
    }

    private void ReadFace(ActiveSurveyComponent survey, ProspectingConsoleComponent console, List<ProspectRock> face)
    {
        var asteroid = survey.Grid;
        if (!TryComp<ProspectableAsteroidComponent>(asteroid, out var data) ||
            !HasComp<MapGridComponent>(asteroid))
            return;

        var local = LocalOrigin(survey, asteroid);
        foreach (var rock in face)
        {
            if (Vector2.DistanceSquared(rock.Position, local) <= console.Range * console.Range &&
                data.Identify(CompOrNull<OreVeinComponent>(rock.Uid)) is { } name && Intact(rock, asteroid))
                survey.Surface.Add((rock, name));
        }

        var assigned = data.Pockets == null;
        data.Pockets ??= AssignPockets(asteroid, data, face, local, console.Range, survey.Sample);
        foreach (var pocket in data.Pockets)
        {
            if (pocket.BuriedOn(face) && InRange(pocket, local, console.Range) &&
                Intact(pocket.Support, asteroid) && IntactVeins(pocket))
                survey.Marks.Add(pocket);
        }

        if (!assigned && survey.Surface.Count + survey.Marks.Count > 0)
            Sample(asteroid, data, survey.Sample, false);
    }
}
