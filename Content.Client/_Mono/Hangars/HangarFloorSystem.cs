using System.Numerics;
using Content.Client.Decals.Overlays;
using Content.Shared._Mono.Hangars;
using Content.Shared.Maps;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;

namespace Content.Client._Mono.Hangars;

public sealed partial class HangarFloorSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SpriteSystem _sprites = default!;

    private List<Entity<MapGridComponent>> _visibleGrids = new();
    private List<(Entity<SpriteComponent> Sprite, Color Color)> _underlay = new();
    private Dictionary<EntityUid, HashSet<Vector2i>> _floors = new();

    internal HashSet<Vector2i>? GetFloor(EntityUid grid) => _floors.GetValueOrDefault(grid);

    private HangarFloorOverlay _overlay = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<TileChangedEvent>(OnTilesChanged);
        SubscribeLocalEvent<HangarDeckComponent, ComponentRemove>(OnRemove);
        _overlay = new HangarFloorOverlay(this);
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        RestoreSprites();
        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
        base.Shutdown();
    }

    private void OnRemove(Entity<HangarDeckComponent> ent, ref ComponentRemove args)
    {
        _floors.Remove(ent.Owner);
    }

    private void OnTilesChanged(ref TileChangedEvent args)
    {
        if (!_floors.TryGetValue(args.Entity.Owner, out var floor) ||
            !_tiles.TryGetDefinition(HangarDeckSystem.DeckTileId, out var deck))
            return;

        foreach (var change in args.Changes)
        {
            if (change.NewTile.TypeId == deck.TileId)
                floor.Add(change.GridIndices);
            else if (change.OldTile.TypeId == deck.TileId)
                floor.Remove(change.GridIndices);
        }
    }

    private void Draw(in OverlayDrawArgs args)
    {
        RestoreSprites();
        if (args.Space == OverlaySpace.WorldSpaceBelowFOV ||
            !_tiles.TryGetDefinition(HangarDeckSystem.DeckTileId, out var definition) ||
            definition is not ContentTileDefinition { UnderlaySprite: { } sprite })
            return;

        var handle = args.WorldHandle;
        var previous = handle.GetTransform();
        _visibleGrids.Clear();
        var grids = EntityQueryEnumerator<HangarDeckComponent, MapGridComponent, TransformComponent>();
        while (grids.MoveNext(out var uid, out var deck, out var grid, out var xform))
        {
            if (xform.MapID != args.MapId)
                continue;

            var visible = _transform.GetInvWorldMatrix(uid).TransformBox(args.WorldAABB);
            if (!visible.Intersects(grid.LocalAABB))
                continue;

            if (!_floors.TryGetValue(uid, out var floor))
            {
                _floors.Add(uid, floor = new());
                var tiles = _maps.GetAllTiles(uid, grid);
                while (tiles.MoveNext(out var tile))
                {
                    if (tile.Value.Tile.TypeId == definition.TileId)
                        floor.Add(tile.Value.GridIndices);
                }
            }

            if (floor.Count == 0)
                continue;

            if (_visibleGrids.Count == 0)
                _maps.FindGridsIntersecting(args.MapId, args.WorldAABB, ref _visibleGrids, approx: true, includeMap: false);

            var matrix = _transform.GetWorldMatrix(uid);
            var texture = _resources.GetResource<TextureResource>(sprite).Texture;
            handle.SetTransform(matrix);
            foreach (var indices in floor)
            {
                var lower = (Vector2) indices * grid.TileSize;
                var area = new Box2(lower, lower + Vector2.One * grid.TileSize);
                if (!visible.Intersects(area))
                    continue;

                handle.DrawTextureRect(texture, area);
                if (_visibleGrids.Count < 2 || deck.BlockedTiles.Contains(indices))
                    continue;

                foreach (var anchored in _maps.GetAnchoredEntities((uid, grid), indices))
                {
                    if (!TryComp<SpriteComponent>(anchored, out var component) || !component.AddToTree ||
                        component.Color.A == 0)
                        continue;

                    if (!CoveredByShip(uid, matrix, area, definition.TileId))
                        break;

                    _underlay.Add(((anchored, component), component.Color));
                }
            }

            if (_overlays.TryGetOverlay<DecalOverlay>(out var decals))
                decals.DrawGrid(args, uid, floor, true);
        }

        handle.SetTransform(previous);
        if (_underlay.Count == 0)
            return;

        _underlay.Sort(static (a, b) =>
        {
            var depth = a.Sprite.Comp.DrawDepth.CompareTo(b.Sprite.Comp.DrawDepth);
            return depth != 0 ? depth : a.Sprite.Comp.RenderOrder.CompareTo(b.Sprite.Comp.RenderOrder);
        });
        var eye = args.Viewport.Eye?.Rotation ?? Angle.Zero;
        foreach (var (entity, _) in _underlay)
        {
            var (position, rotation) = _transform.GetWorldPositionRotation(entity.Owner);
            var component = entity.Comp;
            _sprites.RenderSprite(entity, handle, eye, rotation, position,
                component.EnableDirectionOverride ? component.DirectionOverride : null);
        }
        handle.SetTransform(previous);
        foreach (var (entity, _) in _underlay)
            _sprites.SetColor(entity.AsNullable(), Color.Transparent);
    }

    private bool CoveredByShip(EntityUid owner, Matrix3x2 world, Box2 area, ushort deck)
    {
        area = area.Enlarged(-PhysicsConstants.LinearSlop);
        foreach (var grid in _visibleGrids)
        {
            if (grid.Owner == owner)
                continue;

            var local = (world * _transform.GetInvWorldMatrix(grid.Owner)).TransformBox(area);
            if (!local.Intersects(grid.Comp.LocalAABB))
                continue;

            var tiles = _maps.GetLocalTilesIntersecting(grid.Owner, grid.Comp, local);
            while (tiles.MoveNext(out var tile))
            {
                if (tile.Tile.TypeId == deck)
                    continue;

                var lower = (Vector2) tile.GridIndices * grid.Comp.TileSize;
                var cell = new Box2(lower, lower + Vector2.One * grid.Comp.TileSize);
                var toDeck = _transform.GetWorldMatrix(grid.Owner) * _transform.GetInvWorldMatrix(owner);
                if (cell.Intersects(local) && toDeck.TransformBox(cell).Intersects(area))
                    return true;
            }
        }
        return false;
    }

    private void RestoreSprites()
    {
        foreach (var (entity, color) in _underlay)
            _sprites.SetColor(entity.AsNullable(), color);
        _underlay.Clear();
    }

    private sealed class HangarFloorOverlay : Overlay
    {
        private HangarFloorSystem _system;
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld | OverlaySpace.WorldSpaceBelowFOV;

        public HangarFloorOverlay(HangarFloorSystem system)
        {
            _system = system;
            ZIndex = 9;
        }

        protected override void Draw(in OverlayDrawArgs args) => _system.Draw(args);
    }
}
