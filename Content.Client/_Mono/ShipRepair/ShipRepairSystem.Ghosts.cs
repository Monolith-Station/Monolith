using Content.Client.IconSmoothing;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Maps;
using Robust.Client.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using System.Numerics;

namespace Content.Client._Mono.ShipRepair;

public sealed partial class ShipRepairSystem : SharedShipRepairSystem
{
    // active ghost entities so we can clean them up, this could be an EQE instead but performance
    private readonly Dictionary<GhostPosData, EntityUid> _activeGhosts = new();

    private readonly HashSet<GhostPosData> _visibleGhosts = new();

    private List<Entity<MapGridComponent>> _grids = new();
    private List<GhostPosData> _toRemove = new();
    private List<Entity<ShipRepairToolComponent>> _heldTools = new();
    private List<Entity<ShipRepairToolComponent>> _entityTools = new();

    private Color ghostColor = new Color(255, 128, 0, 128);

    private EntProtoId RepairGhostId = "RepairGhost";

    private ITileDefinition? PlatingDef = default!;

    private void InitGhosts()
    {
        PlatingDef = _tileDefs["Plating"];
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted)
            return;

        var player = _player.LocalEntity;
        if (player == null || !HasComp<RepairDataEyeComponent>(player))
        {
            ClearGhosts();
            return;
        }

        _heldTools.Clear();
        var maxRange = 0f;
        foreach (var hand in _hands.EnumerateHands(player.Value))
        {
            if (hand.HeldEntity is not { } uid || !_toolQuery.TryComp(uid, out var tool) || tool.GhostRenderRadius <= 0f)
                continue;

            _heldTools.Add((uid, tool));
            maxRange = MathF.Max(maxRange, tool.GhostRenderRadius);
        }

        if (maxRange <= 0f)
        {
            ClearGhosts();
            return;
        }

        _visibleGhosts.Clear();

        var playerXform = Transform(player.Value);
        var playerMapPos = _transform.GetMapCoordinates(player.Value, playerXform);

        // find all grids in range so it displays for nearby grids and not just our own
        var searchBox = Box2.CenteredAround(playerMapPos.Position, new Vector2(maxRange * 2, maxRange * 2));
        _grids.Clear();
        _map.FindGridsIntersecting(playerMapPos.MapId, searchBox, ref _grids, true, false);

        foreach (var grid in _grids)
        {
            if (!_dataQuery.TryComp(grid, out var data) || !IsLive(grid))
                continue;

            var tileRange = 0f;
            var entityRange = 0f;
            _entityTools.Clear();
            foreach (var tool in _heldTools)
            {
                if (!CanRepairGrid(grid, tool))
                    continue;

                if (tool.Comp.EnableTileRepair)
                    tileRange = MathF.Max(tileRange, tool.Comp.GhostRenderRadius);
                if (!tool.Comp.EnableEntityRepair)
                    continue;

                entityRange = MathF.Max(entityRange, tool.Comp.GhostRenderRadius);
                _entityTools.Add(tool);
            }

            var range = MathF.Max(tileRange, entityRange);
            if (range <= 0f)
                continue;

            var shiftVec = new Vector2(range);
            var localPos = _transform.ToCoordinates(grid.Owner, playerMapPos);

            // search for all chunks we should look in in a square
            var minTile = _map.LocalToTile(grid, grid, localPos.Offset(-shiftVec));
            var maxTile = _map.LocalToTile(grid, grid, localPos.Offset(shiftVec));

            var minChunk = GetRepairChunkIndices(minTile, data.ChunkSize);
            var maxChunk = GetRepairChunkIndices(maxTile, data.ChunkSize);

            for (var x = minChunk.X; x <= maxChunk.X; x++)
            {
                for (var y = minChunk.Y; y <= maxChunk.Y; y++)
                {
                    var chunkIndices = new Vector2i(x, y);
                    if (!data.Chunks.TryGetValue(chunkIndices, out var chunk))
                        continue;

                    // process entity ghosts
                    if (entityRange > 0f)
                        FindEntityGhosts(grid, data, chunkIndices, chunk, localPos.Position, entityRange);

                    // process tile ghosts
                    if (tileRange <= 0f)
                        continue;

                    for (var i = 0; i < chunk.Tiles.Length; i++)
                    {
                        var storedTileId = chunk.Tiles[i];
                        if (storedTileId == Tile.Empty.TypeId)
                            continue;

                        var rx = i % data.ChunkSize;
                        var ry = i / data.ChunkSize;
                        var tileIndices = chunkIndices * data.ChunkSize + new Vector2i(rx, ry);

                        var tileLocal = _map.TileCenterToVector(grid, tileIndices);
                        if (Vector2.DistanceSquared(tileLocal, localPos.Position) > tileRange * tileRange
                            || _map.GetTileRef(grid, tileIndices).Tile.TypeId == storedTileId
                            || _grids.Count > 1 && !CanPlaceTile(grid, tileIndices))
                            continue;

                        _visibleGhosts.Add(new((grid, data, grid.Comp), chunkIndices, i, true, data.Revision));
                    }
                }
            }
        }

        // check which ghosts went out of range
        _toRemove.Clear();
        foreach (var (key, uid) in _activeGhosts)
            if (!_visibleGhosts.Contains(key) || !IsLive(uid))
                _toRemove.Add(key);

        foreach (var key in _toRemove)
        {
            QueueDel(_activeGhosts[key]);
            _activeGhosts.Remove(key);
        }

        foreach (var key in _visibleGhosts)
        {
            if (_activeGhosts.ContainsKey(key))
                continue;

            var (grid, chunkIdx, id, isTile, _) = key;

            if (grid.Comp1.Chunks.TryGetValue(chunkIdx, out var chunk))
            {
                if (isTile)
                {
                    var tileId = chunk.Tiles[id];
                    var rx = id % grid.Comp1.ChunkSize;
                    var ry = id / grid.Comp1.ChunkSize;
                    var tileIndices = chunkIdx * grid.Comp1.ChunkSize + new Vector2i(rx, ry);

                    SpawnTileGhost(key, tileIndices, tileId);
                }
                else if (chunk.Entities.TryGetValue(id, out var spec))
                {
                    var protoId = grid.Comp1.EntityPalette[spec.ProtoIndex];
                    SpawnEntityGhost(key, spec, protoId);
                }
            }
        }
    }

    private void FindEntityGhosts(Entity<MapGridComponent> grid, ShipRepairDataComponent data, Vector2i chunkIndices,
        ShipRepairChunk chunk, Vector2 player, float range)
    {
        foreach (var (id, spec) in chunk.Entities)
        {
            var distance = Vector2.DistanceSquared(spec.LocalPosition, player);
            if (distance > range * range || IsInstalled(grid, spec) || !CanReinstate(spec, out _)
                || !TryGetPrototype(data, spec, out var proto) || !proto.HasComp<ShipRepairableComponent>(Factory))
                continue;

            foreach (var tool in _entityTools)
            {
                var radius = tool.Comp.GhostRenderRadius;
                if (distance > radius * radius || !CanRepairPrototype(tool, proto))
                    continue;

                var indices = _map.LocalToTile(grid, grid.Comp, new EntityCoordinates(grid, spec.LocalPosition));
                if ((_grids.Count == 1 || CanPlaceTile(grid, indices)) && !HasConflict(grid, indices, chunk, spec, proto))
                    _visibleGhosts.Add(new((grid, data, grid.Comp), chunkIndices, id, false, data.Revision));
                break;
            }
        }
    }

    private void ClearGhosts()
    {
        foreach (var uid in _activeGhosts.Values)
            QueueDel(uid);

        _activeGhosts.Clear();
        _visibleGhosts.Clear();
        _toRemove.Clear();
        _grids.Clear();
        _heldTools.Clear();
        _entityTools.Clear();
    }

    private void SpawnEntityGhost(GhostPosData key, ShipRepairEntitySpecifier spec, EntProtoId protoId)
    {
        if (_proto.TryIndex(protoId, out var proto)
            && proto.TryComp<SpriteComponent>(out var specSprite, Factory))
        {
            // needed so it doesn't fall off if offgrid
            var ghost = SpawnAttachedTo(RepairGhostId, new EntityCoordinates(key.Grid, Vector2.Zero));
            _parent.SetForceParent(ghost, new EntityCoordinates(key.Grid, spec.LocalPosition));
            _transform.SetLocalRotationNoLerp(ghost, spec.Rotation);

            var sprite = _serialization.CreateCopy(specSprite, notNullableOverride: true);
            AddComp(ghost, sprite);
            var ent = (ghost, sprite);

            if (proto.TryComp<IconSmoothComponent>(out var specSmooth, Factory))
            {
                var smooth = _serialization.CreateCopy(specSmooth, notNullableOverride: true);
                AddComp(ghost, smooth);
            }

            _sprite.SetColor(ent, ghostColor);
            _sprite.SetVisible(ent, true);
            _sprite.SetDrawDepth(ent, (int)Content.Shared.DrawDepth.DrawDepth.Objects);

            var i = 0;
            foreach (var layer in sprite.AllLayers)
            {
                sprite.LayerSetShader(i, "unshaded");
                i++;
            }

            _metaData.SetEntityName(ghost, Loc.GetString("repair-ghost-name", ("proto", proto.Name)));

            _activeGhosts[key] = ghost;
        }
    }

    private void SpawnTileGhost(GhostPosData key, Vector2i indices, int tileId)
    {
        if (_tileDefs.TryGetDefinition(tileId, out var def)
            && def is ContentTileDefinition tileDef)
        {
            var localPos = _map.TileCenterToVector((key.Grid, key.Grid.Comp2), indices);
            var ghost = SpawnAttachedTo(RepairGhostId, new EntityCoordinates(key.Grid, Vector2.Zero));
            _parent.SetForceParent(ghost, new EntityCoordinates(key.Grid, localPos));

            var sprite = EnsureComp<SpriteComponent>(ghost);
            var ent = (ghost, sprite);

            // render everything with plating sprite because tile sprites are evil and are a string of their variants
            if (PlatingDef?.Sprite != null)
            {
                var layer = _sprite.AddBlankLayer(ent, 0);
                _sprite.LayerSetTexture(ent, 0, PlatingDef.Sprite.Value);
                _sprite.LayerSetVisible(layer, true);
                sprite.LayerSetShader(0, "unshaded");
            }

            _sprite.SetColor(ghost, ghostColor);
            _sprite.SetDrawDepth(ghost, (int)Content.Shared.DrawDepth.DrawDepth.FloorObjects);

            _metaData.SetEntityName(ghost, Loc.GetString("repair-ghost-name", ("proto", Loc.GetString(tileDef.Name))));

            _activeGhosts[key] = ghost;
        }
    }

    private record struct GhostPosData(Entity<ShipRepairDataComponent, MapGridComponent> Grid, Vector2i ChunkIndices, int Id, bool IsTile, uint Revision);
}
