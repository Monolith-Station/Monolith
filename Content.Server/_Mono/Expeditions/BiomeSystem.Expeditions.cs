using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    internal void ReserveDistrict(EntityUid uid, MapGridComponent grid, ICollection<Vector2i> footprint)
    {
        if (!_biomeQuery.TryGetComponent(uid, out var biome))
            return;

        foreach (var tile in footprint)
        {
            var chunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
            biome.ModifiedTiles.GetOrNew(chunk).Add(tile);
        }

        foreach (var entities in biome.LoadedEntities.Values)
        foreach (var (entity, tile) in entities)
        {
            if (footprint.Contains(tile) && _xformQuery.TryGetComponent(entity, out var transform) &&
                transform.Anchored && transform.GridUid == uid &&
                _mapSystem.LocalToTile(uid, grid, transform.Coordinates) == tile && EntityManager.IsDefault(entity))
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
