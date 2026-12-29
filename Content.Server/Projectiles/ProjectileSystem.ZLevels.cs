// Mono Start - Cross-Z projectile routing, eris-webserv/Monolith pzn_planet_redo
using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server.Projectiles;

public sealed partial class ProjectileSystem
{
    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private SharedMapSystem _zShotTiles = default!;
    [Dependency] private SharedTransformSystem _zTransform = default!;
    [Dependency] private SharedPhysicsSystem _zPhysics = default!;

    internal record struct ZShot(EntityUid Source, EntityUid Anchor, bool Up, Vector2 Origin, Vector2 Aim, Vector2 Direction);

    internal ZShot? PlanZShot(EntityUid? user, MapCoordinates from, MapCoordinates aim)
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

    private bool AtOrigin(TransformComponent xform, Vector2 origin) =>
        Vector2.DistanceSquared(_zTransform.GetWorldPosition(xform), origin) <= PhysicsConstants.LinearSlop * PhysicsConstants.LinearSlop;

    internal void ArmZShot(Entity<ProjectileComponent> projectile, ZShot shot)
    {
        if (!TryComp(projectile, out TransformComponent? xform) || xform.MapUid != shot.Source ||
            !AtOrigin(xform, shot.Origin))
            return;

        var state = EnsureComp<CEZShotComponent>(projectile);
        state.Shot = shot;
        state.Projectile = projectile.Comp;
        _hasZLaunch |= projectile.Comp.LaunchOffset != Vector2.Zero;
    }

    internal MapCoordinates? GetHitscanDestination(ZShot shot, Vector2 direction)
    {
        var advance = Vector2.Dot(direction, shot.Direction);
        if (advance <= 0f)
            return null;

        var crossing = shot.Origin + direction * (Vector2.Dot(shot.Aim - shot.Origin, shot.Direction) / advance);
        return TryGetZShotDestination(shot, crossing, out var destination) ? destination : null;
    }

    private bool TryGetZShotDestination(ZShot shot, Vector2 crossing, out MapCoordinates destination)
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

    private void CrossZShot(EntityUid uid, TransformComponent xform, PhysicsComponent body, MapCoordinates destination)
    {
        var velocity = _zPhysics.GetMapLinearVelocity(uid, body, xform);
        var rotation = _zTransform.GetWorldRotation(xform);
        _zTransform.SetMapCoordinates((uid, xform), destination);
        _zTransform.SetWorldRotation(xform, rotation);
        var parentVelocity = _zPhysics.GetMapLinearVelocity(uid, body, xform) - body.LinearVelocity;
        _zPhysics.SetLinearVelocity(uid, velocity - parentVelocity, body: body);
    }
}

[UnsavedComponent, RegisterComponent]
public sealed partial class CEZShotComponent : Component
{
    internal ProjectileSystem.ZShot Shot;
    internal ProjectileComponent Projectile = default!;
    internal Vector2? Start;
    internal Vector2 SweepOffset;
    internal Vector2 Remainder;
    internal MapCoordinates Destination;
    internal bool SourceClear;
}
// Mono End
