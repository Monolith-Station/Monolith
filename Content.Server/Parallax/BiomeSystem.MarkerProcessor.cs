using System.Linq;
using Content.Server.Ghost.Roles.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Markers;
using Robust.Shared.Collections;
using Robust.Shared.Map.Components;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private IEnumerable<object?> BuildMarkerChunks(BiomeComponent biome, EntityUid uid, MapGridComponent grid,
        int seed, Dictionary<string, HashSet<Vector2i>> markers)
    {
        var forcedLayers = biome.ForcedMarkerLayers.ToHashSet();
        biome.ForcedMarkerLayers.ExceptWith(forcedLayers);
        var idx = 0;
        foreach (var (layer, chunks) in markers)
        {
            idx++;
            var loaded = biome.LoadedMarkers.GetOrNew(layer);
            var prototype = ProtoManager.Index<BiomeMarkerLayerPrototype>(layer);
            foreach (var chunk in chunks)
            {
                yield return null;
                if (loaded.Contains(chunk))
                    continue;
                var forced = forcedLayers.Contains(layer);
                var rand = new Random(seed + chunk.X * ChunkSize + chunk.Y + idx);
                var buffer = (int) (prototype.Radius / 2f);
                var bounds = new Box2i(chunk + buffer, chunk + prototype.Size - buffer);
                var count = Math.Min((int) (bounds.Area / (prototype.Radius * prototype.Radius)), prototype.MaxCount);
                var spawnSet = new Dictionary<Vector2i, string?>();
                var existing = new HashSet<EntityUid>();
                if (count > 0)
                    foreach (var step in GetMarkerNodeSteps(uid, biome, grid, prototype, forced, bounds, count, rand,
                                 spawnSet, existing, true))
                        yield return step;
                foreach (var ent in existing)
                {
                    if (forced && !Deleted(ent))
                        Del(ent);
                    yield return null;
                }
                foreach (var node in spawnSet.Keys)
                {
                    var origin = SharedMapSystem.GetChunkIndices(node, ChunkSize) * ChunkSize;
                    var nodes = biome.PendingMarkers.GetOrNew(origin).GetOrNew(layer);
                    if (!nodes.Contains(node))
                        nodes.Add(node);
                    yield return null;
                }
                loaded.Add(chunk);
            }
        }
    }

    public void GetMarkerNodes(EntityUid uid, BiomeComponent biome, MapGridComponent grid,
        BiomeMarkerLayerPrototype layer, bool forced, Box2i bounds, int count, Random rand,
        out Dictionary<Vector2i, string?> spawnSet, out HashSet<EntityUid> existingEnts, bool emptyTiles = true)
    {
        spawnSet = new();
        existingEnts = new();
        foreach (var _ in GetMarkerNodeSteps(uid, biome, grid, layer, forced, bounds, count, rand,
                     spawnSet, existingEnts, emptyTiles))
        {
        }
    }

    private IEnumerable<object?> GetMarkerNodeSteps(EntityUid uid, BiomeComponent biome, MapGridComponent grid,
        BiomeMarkerLayerPrototype layer, bool forced, Box2i bounds, int count, Random rand,
        Dictionary<Vector2i, string?> spawnSet, HashSet<EntityUid> existingEnts, bool emptyTiles)
    {
        var remaining = _tilePool.Get();
        try
        {
            var nodeEntities = new Dictionary<Vector2i, EntityUid?>();
            var nodeMask = new Dictionary<Vector2i, string?>();
            for (var x = bounds.Left; x < bounds.Right; x++)
            for (var y = bounds.Bottom; y < bounds.Top; y++)
            {
                yield return null;
                var node = new Vector2i(x, y);
                if (!emptyTiles && (!_mapSystem.TryGetTile(grid, node, out var tile) || tile.IsEmpty))
                    continue;
                var enumerator = _mapSystem.GetAnchoredEntitiesEnumerator(uid, grid, node);
                enumerator.MoveNext(out var existing);
                if (!forced && existing != null)
                    continue;
                TryGetEntity(node, biome, (uid, grid), out var proto);
                if (layer.EntityMask.Count > 0 && (proto == null || !layer.EntityMask.ContainsKey(proto)) ||
                    proto != null && layer.Prototype != null)
                    continue;
                remaining.Add(node);
                nodeEntities.Add(node, existing);
                nodeMask.Add(node, proto);
            }

            var frontier = new ValueList<Vector2i>(32);
            for (var i = 0; i < count; i++)
            {
                var size = rand.Next(layer.MinGroupSize, layer.MaxGroupSize + 1);
                while (size > 0 && remaining.Count > 0)
                {
                    var start = rand.PickAndTake(remaining);
                    frontier.Clear();
                    frontier.Add(start);
                    while (frontier.Count > 0 && size > 0)
                    {
                        yield return null;
                        var index = rand.Next(frontier.Count);
                        var node = frontier[index];
                        frontier.RemoveSwap(index);
                        remaining.Remove(node);
                        for (var x = -1; x <= 1; x++)
                        for (var y = -1; y <= 1; y++)
                        {
                            var neighbor = new Vector2i(node.X + x, node.Y + y);
                            if (!frontier.Contains(neighbor) && remaining.Contains(neighbor))
                                frontier.Add(neighbor);
                        }
                        spawnSet.Add(node, nodeMask[node]);
                        size--;
                        if (nodeEntities[node] is { } existing)
                            existingEnts.Add(existing);
                    }
                }
            }
        }
        finally
        {
            _tilePool.Return(remaining);
        }
    }

    private IEnumerable<object?> LoadChunkMarkers(BiomeComponent biome, EntityUid uid, MapGridComponent grid,
        Vector2i chunk, int seed)
    {
        if (!biome.PendingMarkers.TryGetValue(chunk, out var layers))
            yield break;
        var modified = biome.ModifiedTiles.GetOrNew(chunk);
        foreach (var (layer, nodes) in layers.ToArray())
        {
            var prototype = ProtoManager.Index<BiomeMarkerLayerPrototype>(layer);
            foreach (var node in nodes.ToArray())
            {
                yield return null;
                if (modified.Contains(node) || HasAnchoredEntity(uid, grid, node))
                    continue;
                if (TryGetBiomeTile(node, biome.Layers, seed, (uid, grid), out var tile))
                    _mapSystem.SetTile(uid, grid, node, tile.Value);
                string? spawn = TryGetEntity(node, biome, (uid, grid), out var natural) &&
                    prototype.EntityMask.TryGetValue(natural, out var masked) ? masked : prototype.Prototype;
                var ent = EntityManager.CreateEntityUninitialized(spawn, _mapSystem.GridTileToLocal(uid, grid, node));
                RemComp<GhostTakeoverAvailableComponent>(ent);
                RemComp<GhostRoleComponent>(ent);
                EntityManager.InitializeAndStartEntity(ent);
                modified.Add(node);
            }
        }
        FinishChunk(biome, chunk, modified);
        biome.PendingMarkers.Remove(chunk);
    }
}
