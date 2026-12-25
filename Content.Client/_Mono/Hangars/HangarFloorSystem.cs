using System.Numerics;
using Content.Shared._Mono.Hangars;
using Content.Shared.Maps;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Mono.Hangars;

public sealed partial class HangarFloorSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private Dictionary<EntityUid, HashSet<Vector2i>> _floors = new();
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
        if (!_tiles.TryGetDefinition(HangarDeckSystem.DeckTileId, out var definition) ||
            definition is not ContentTileDefinition { Sprite: { } sprite })
            return;

        var handle = args.WorldHandle;
        var previous = handle.GetTransform();
        var grids = EntityQueryEnumerator<HangarDeckComponent, MapGridComponent, TransformComponent>();
        while (grids.MoveNext(out var uid, out _, out var grid, out var xform))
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

            var texture = _resources.GetResource<TextureResource>(sprite).Texture;
            handle.SetTransform(_transform.GetWorldMatrix(uid));
            foreach (var indices in floor)
            {
                var lower = (Vector2) indices * grid.TileSize;
                var area = new Box2(lower, lower + Vector2.One * grid.TileSize);
                if (visible.Intersects(area))
                    handle.DrawTextureRect(texture, area);
            }
        }
        handle.SetTransform(previous);
    }

    private sealed class HangarFloorOverlay : Overlay
    {
        private HangarFloorSystem _system;
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

        public HangarFloorOverlay(HangarFloorSystem system)
        {
            _system = system;
            ZIndex = 9;
        }

        protected override void Draw(in OverlayDrawArgs args) => _system.Draw(args);
    }
}
