// Mono Start - Cross-Z projectile routing, eris-webserv/Monolith pzn_planet_redo
using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;

namespace Content.Shared.Projectiles;

public abstract partial class SharedProjectileSystem
{
    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private SharedMapSystem _zShotTiles = default!;

    public record struct ZShot(EntityUid Source, EntityUid Anchor, bool Up, Vector2 Origin, Vector2 Aim, Vector2 Direction);

    public ZShot? PlanZShot(EntityUid? user, MapCoordinates from, MapCoordinates aim)
    {
        if (user is not { } shooter || from.MapId != aim.MapId ||
            !TryComp(shooter, out TransformComponent? xform) || xform.MapID != from.MapId ||
            xform.MapUid is not { } map)
            return null;

        var up = TryComp<CEZLevelViewerComponent>(shooter, out var viewer) && viewer.LookUp;
        if (!_zLevels.TryMapOffset(map, up ? 1 : -1, out var anchor))
            return null;

        var delta = aim.Position - from.Position;
        var length = delta.Length();
        if (!float.IsFinite(length) || length <= 0f || !AtOrigin(xform, from.Position) ||
            HasZShotFloor(up ? anchor.Owner : map, aim.Position))
            return null;

        return new ZShot(map, anchor.Owner, up, from.Position, aim.Position, delta / length);
    }

    protected bool AtOrigin(TransformComponent xform, Vector2 origin) =>
        Vector2.DistanceSquared(_transform.GetWorldPosition(xform), origin) <= PhysicsConstants.LinearSlop * PhysicsConstants.LinearSlop;

    public MapCoordinates? GetZShotDestination(ZShot shot, Vector2 direction)
    {
        var advance = Vector2.Dot(direction, shot.Direction);
        if (advance <= 0f)
            return null;

        var crossing = shot.Origin + direction * (Vector2.Dot(shot.Aim - shot.Origin, shot.Direction) / advance);
        return TryGetZShotDestination(shot, crossing, out var destination) ? destination : null;
    }

    protected bool TryGetZShotDestination(ZShot shot, Vector2 crossing, out MapCoordinates destination)
    {
        destination = default;
        if (!float.IsFinite(crossing.LengthSquared()) || TerminatingOrDeleted(shot.Source) ||
            EntityManager.IsQueuedForDeletion(shot.Source) || TerminatingOrDeleted(shot.Anchor) ||
            EntityManager.IsQueuedForDeletion(shot.Anchor) ||
            !_zLevels.TryMapOffset(shot.Source, shot.Up ? 1 : -1, out var anchor, out var map) ||
            anchor.Owner != shot.Anchor || HasZShotFloor(shot.Up ? shot.Anchor : shot.Source, crossing))
            return false;

        var lower = shot.Up ? shot.Source : shot.Anchor;
        var upper = shot.Up ? shot.Anchor : shot.Source;
        var sourceProgress = shot.Up ? 0f : 1f;
        if (TryComp<CEZTransitMapComponent>(shot.Source, out var sourceTransit))
        {
            if (sourceTransit.LowerMap is not { } lowerAnchor || sourceTransit.UpperMap is not { } upperAnchor)
                return false;

            lower = lowerAnchor;
            upper = upperAnchor;
            sourceProgress = _zLevels.GetTransitProgress(sourceTransit);
        }

        var bestProgress = -1f;
        var query = EntityQueryEnumerator<CEZTransitMapComponent, MapComponent>();
        while (query.MoveNext(out var uid, out var transit, out var transitMap))
        {
            if (uid == shot.Source || transit.LowerMap != lower || transit.UpperMap != upper ||
                TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;

            var progress = _zLevels.GetTransitProgress(transit);
            if (shot.Up)
            {
                if (progress > sourceProgress && HasZShotFloor(uid, crossing))
                    return false;
                continue;
            }

            if (progress <= bestProgress || (sourceTransit != null ? progress >= sourceProgress : progress > sourceProgress) ||
                !HasZShotFloor(uid, crossing))
                continue;

            bestProgress = progress;
            map = transitMap;
        }

        destination = new MapCoordinates(crossing, map.MapId);
        return true;
    }

    private bool HasZShotFloor(EntityUid map, Vector2 position) =>
        _zShotTiles.TryFindGridAt(map, position, out var uid, out var grid) &&
        _zShotTiles.TryGetTileRef(uid, grid, position, out var tile) && !tile.Tile.IsEmpty;
}
// Mono End
