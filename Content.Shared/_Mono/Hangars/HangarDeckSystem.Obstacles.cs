using System.Numerics;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;

namespace Content.Shared._Mono.Hangars;

public sealed partial class HangarDeckSystem
{
    private void InitializeObstacles()
    {
        SubscribeLocalEvent<AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<CollisionChangeEvent>(OnCollisionChanged);
        SubscribeLocalEvent<CollisionLayerChangeEvent>(OnLayerChanged);
        SubscribeLocalEvent<DoorComponent, BeforeDoorClosedEvent>(OnDoorClosing);
    }

    private void OnAnchorChanged(ref AnchorStateChangedEvent args)
    {
        DirtyObstacle(args.Transform);
    }

    private void OnCollisionChanged(ref CollisionChangeEvent args)
    {
        if (TryComp(args.BodyUid, out TransformComponent? xform) && xform.Anchored)
            DirtyObstacle(xform);
    }

    private void OnLayerChanged(ref CollisionLayerChangeEvent args)
    {
        if (TryComp(args.Body.Owner, out TransformComponent? xform) && xform.Anchored)
            DirtyObstacle(xform);
    }

    private void DirtyObstacle(TransformComponent xform)
    {
        if (xform.GridUid is not { } uid || !TryComp<HangarDeckComponent>(uid, out var deck) ||
            deck.NeedsFullScan || !TryComp<MapGridComponent>(uid, out var grid) ||
            !_tiles.TryGetDefinition(DeckTileId, out var definition))
            return;

        var tile = _maps.GetTileRef(uid, grid, xform.Coordinates);
        if (tile.Tile.TypeId != definition.TileId)
            return;

        var cell = new Box2i(tile.GridIndices, tile.GridIndices + Vector2i.One);
        deck.DirtyBounds = deck.DirtyBounds?.Union(cell) ?? cell;
        deck.NeedsPrune = true;
    }

    public bool HasSolidAnchor(Entity<MapGridComponent> grid, Vector2i cell)
    {
        var anchored = _maps.GetAnchoredEntities(grid, cell);
        while (anchored.MoveNext(out var uid))
        {
            if (TryComp<PhysicsComponent>(uid, out var physics) && physics.CanCollide && physics.Hard &&
                !TerminatingOrDeleted(uid.Value))
                return true;
        }
        return false;
    }

    private void OnDoorClosing(EntityUid uid, DoorComponent component, BeforeDoorClosedEvent args)
    {
        var xform = Transform(uid);
        if (args.Cancelled || !xform.Anchored || xform.GridUid is not { } hangar ||
            !HasComp<HangarDeckComponent>(hangar) || !TryComp<MapGridComponent>(hangar, out var grid) ||
            !_tiles.TryGetDefinition(DeckTileId, out var deck) ||
            _maps.GetTileRef(hangar, grid, xform.Coordinates).Tile.TypeId != deck.TileId)
            return;

        var center = _transform.GetWorldPosition(xform);
        var size = new Vector2(grid.TileSize - 2 * PhysicsConstants.PolygonRadius);
        var bounds = new Box2Rotated(Box2.CenteredAround(center, size), _transform.GetWorldRotation(hangar), center);
        _nearbyGrids.Clear();
        _maps.FindGridsIntersecting(xform.MapID, bounds, ref _nearbyGrids, approx: false, includeMap: false);
        foreach (var other in _nearbyGrids)
        {
            if (other.Owner == hangar || TerminatingOrDeleted(other.Owner))
                continue;

            args.Cancel();
            return;
        }
    }
}
