using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Shared.Parallax.Biomes;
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
        var chunk = DistrictChunk(tile);
        return biome.LoadedEntities.TryGetValue(chunk, out var loaded) &&
            loaded.TryGetValue(uid, out var original) && original == tile;
    }

    private static Vector2i DistrictChunk(Vector2i tile) => SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;

    internal async Task FillBedrock(EntityUid map, MapGridComponent grid, BiomeTemplatePrototype template,
        int seed, ICollection<Vector2i> footprint, Func<Task> suspend)
    {
        var biome = Factory.GetComponent<BiomeComponent>();
        biome.Enabled = false;
        biome.Seed = seed;
        biome.Template = template.ID;
        AddComp(map, biome);
        await ReserveDistrict(map, grid, footprint, suspend);
        if (grid.Deleted || biome.Deleted)
            return;

        var batch = new List<(Vector2i, Tile)>(128);
        var remaining = footprint.Count;
        foreach (var tile in footprint)
        {
            CollectBedrock(map, grid, biome, tile, batch, 2);
            if (--remaining > 0 && batch.Count < 100 && remaining % 128 != 0)
                continue;
            _mapSystem.SetTiles(map, grid, batch);
            foreach (var (point, floor) in batch)
            {
                PlaceRock(map, grid, biome, point, floor);
                await suspend();
                if (grid.Deleted || biome.Deleted)
                    return;
            }
            batch.Clear();
        }
    }

    internal void ExposeBedrock(EntityUid map, MapGridComponent grid, Vector2i tile, bool excavated = false)
    {
        if (TerminatingOrDeleted(map) || EntityManager.IsQueuedForDeletion(map) ||
            !_biomeQuery.TryGetComponent(map, out var biome) || biome.LoadedEntities.Count == 0)
            return;

        if (excavated && TryGetTile(tile, biome.Layers, biome.Seed, (map, grid), out var sand))
        {
            biome.ModifiedTiles.GetOrNew(DistrictChunk(tile)).Add(tile);
            _mapSystem.SetTile(map, grid, tile, sand.Value);
        }

        _frontier.Clear();
        CollectBedrock(map, grid, biome, tile, _frontier, ChunkSize / 2);
        if (_frontier.Count == 0)
            return;

        var batch = _frontier;
        _mapSystem.SetTiles(map, grid, batch);
        foreach (var (point, floor) in batch)
            PlaceRock(map, grid, biome, point, floor);
    }

    private List<(Vector2i, Tile)> _frontier = new();

    private void CollectBedrock(EntityUid map, MapGridComponent grid, BiomeComponent biome, Vector2i center,
        List<(Vector2i, Tile)> batch, int radius)
    {
        for (var x = -radius; x <= radius; x++)
        for (var y = -radius; y <= radius; y++)
        {
            var tile = center + new Vector2i(x, y);
            if (!biome.ModifiedTiles.GetOrNew(DistrictChunk(tile)).Add(tile) ||
                _mapSystem.TryGetTile(grid, tile, out var existing) && !existing.IsEmpty)
                continue;
            if (TryGetTile(tile, biome.Layers, biome.Seed, (map, grid), out var floor))
                batch.Add((tile, floor.Value));
        }
    }

    private void PlaceRock(EntityUid map, MapGridComponent grid, BiomeComponent biome, Vector2i tile, Tile floor)
    {
        if (!TryGetEntity(tile, biome.Layers, floor, biome.Seed, (map, grid), out var prototype))
            return;
        var rock = SpawnAttachedTo(prototype, _mapSystem.GridTileToLocal(map, grid, tile));
        var seam = AddComp<DistrictRockComponent>(rock);
        seam.Basement = map;
        seam.Tile = tile;
        biome.LoadedEntities.GetOrNew(DistrictChunk(tile)).Add(rock, tile);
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
            biome.ModifiedTiles.GetOrNew(DistrictChunk(tile)).Add(tile);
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
