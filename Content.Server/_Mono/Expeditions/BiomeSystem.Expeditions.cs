using System.Threading.Tasks;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    internal bool IsDistrictTerrain(EntityUid map, MapGridComponent grid, EntityUid uid)
    {
        if (!_biomeQuery.TryGetComponent(map, out var biome) || !_xformQuery.TryGetComponent(uid, out var xform) ||
            !xform.Anchored || xform.GridUid != map)
            return false;

        var tile = _mapSystem.LocalToTile(map, grid, xform.Coordinates);
        var chunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
        return biome.LoadedEntities.TryGetValue(chunk, out var loaded) &&
            loaded.TryGetValue(uid, out var original) && original == tile;
    }

    internal void RetireDistrictTerrain(EntityUid uid)
    {
        if (!_biomeQuery.TryGetComponent(uid, out var biome))
            return;

        SetEnabled((uid, biome), false);
        biome.LoadedEntities.Clear();
        biome.LoadedDecals.Clear();
        biome.LoadedChunks.Clear();
    }

    internal async Task ReserveDistrict(EntityUid uid, MapGridComponent grid, ICollection<Vector2i> footprint,
        Func<Task> suspend)
    {
        if (!_biomeQuery.TryGetComponent(uid, out var biome))
            return;

        var processed = 0;
        foreach (var tile in footprint)
        {
            var chunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
            biome.ModifiedTiles.GetOrNew(chunk).Add(tile);
            if (++processed % 1024 != 0)
                continue;

            await suspend();
            if (TerminatingOrDeleted(uid) || biome.Deleted)
                return;
        }

        foreach (var entities in biome.LoadedEntities.Values)
        foreach (var (entity, tile) in entities)
        {
            if (footprint.Contains(tile) && _xformQuery.TryGetComponent(entity, out var transform) &&
                transform.Anchored && transform.GridUid == uid &&
                _mapSystem.LocalToTile(uid, grid, transform.Coordinates) == tile)
                QueueDel(entity);
        }

        foreach (var decals in biome.LoadedDecals.Values)
        foreach (var (decal, tile) in decals)
        {
            if (footprint.Contains(tile) && _decals.RemoveDecal(uid, decal))
                decals.Remove(decal);
        }
    }
}
