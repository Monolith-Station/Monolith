using System.Numerics;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Content.Shared.Physics;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;

namespace Content.Shared._Mono.Hangars;

public abstract partial class HangarDeckSystem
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
            !TryComp<MapGridComponent>(uid, out var grid) ||
            !_tiles.TryGetDefinition(DeckTileId, out var definition))
            return;

        var tile = _maps.GetTileRef(uid, grid, xform.Coordinates);
        if (tile.Tile.TypeId != definition.TileId)
            return;

        if (deck.Index is { Initialized: true } index)
            index.Pending.Add(tile.GridIndices);
        if (deck.NativeContacts)
        {
            InvalidateContactTile(uid, tile.GridIndices);
            return;
        }
        if (!TryComp<HangarContactCacheComponent>(uid, out var cache) || cache.NeedsFullScan)
            return;

        var cell = new Box2i(tile.GridIndices, tile.GridIndices + Vector2i.One);
        cache.DirtyBounds = cache.DirtyBounds?.Union(cell) ?? cell;
        cache.NeedsPrune = true;
    }

    private void UpdateDeckIndex(Entity<MapGridComponent> grid, HangarDeckComponent deck, HangarDeckComponent.DeckIndex index)
    {
        if (index.Initialized && index.Pending.Count == 0)
            return;
        if (!_tiles.TryGetDefinition(DeckTileId, out var definition))
            return;

        var changed = false;
        if (!index.Initialized)
        {
            var tiles = _maps.GetAllTiles(grid.Owner, grid.Comp);
            while (tiles.MoveNext(out var tile))
            {
                if (tile.Value.Tile.TypeId != definition.TileId)
                    continue;

                var cell = tile.Value.GridIndices;
                index.Tiles.Add(cell);
                IncludeTile(index, cell);
                if (HasSolidAnchor(grid, cell))
                    changed |= deck.BlockedTiles.Add(cell);
            }
            index.Initialized = true;
        }

        var shrink = false;
        foreach (var cell in index.Pending)
        {
            var present = _maps.GetTileRef(grid, cell).Tile.TypeId == definition.TileId;
            if (present && index.Tiles.Add(cell))
                IncludeTile(index, cell);
            else if (!present && index.Tiles.Remove(cell) && index.Bounds is { } bounds)
                shrink |= cell.X == bounds.Left || cell.X == bounds.Right - 1 ||
                          cell.Y == bounds.Bottom || cell.Y == bounds.Top - 1;

            changed |= present && HasSolidAnchor(grid, cell)
                ? deck.BlockedTiles.Add(cell)
                : deck.BlockedTiles.Remove(cell);
        }
        index.Pending.Clear();

        if (shrink)
        {
            index.Bounds = null;
            foreach (var cell in index.Tiles)
                IncludeTile(index, cell);
        }
        if (changed)
            Dirty(grid.Owner, deck);
    }

    private static void IncludeTile(HangarDeckComponent.DeckIndex index, Vector2i cell)
    {
        var area = new Box2i(cell, cell + Vector2i.One);
        index.Bounds = index.Bounds?.Union(area) ?? area;
    }

    public bool HasSolidAnchor(Entity<MapGridComponent> grid, Vector2i cell, bool requireMovementBlock = true)
    {
        var anchored = _maps.GetAnchoredEntities(grid, cell);
        while (anchored.MoveNext(out var uid))
        {
            if (!TryComp<PhysicsComponent>(uid, out var physics) || !physics.CanCollide || !physics.Hard ||
                TerminatingOrDeleted(uid.Value))
                continue;

            if (!requireMovementBlock)
                return true;

            if ((physics.CollisionLayer & (int) CollisionGroup.MobMask) == 0 ||
                !TryComp<FixturesComponent>(uid, out var fixtures))
                continue;

            foreach (var fixture in fixtures.Fixtures.Values)
            {
                if (fixture.Hard && (fixture.CollisionLayer & (int) CollisionGroup.MobMask) != 0)
                    return true;
            }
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
