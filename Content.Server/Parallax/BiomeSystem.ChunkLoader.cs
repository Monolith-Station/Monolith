using System.Linq;
using System.Numerics;
using Content.Shared.Parallax.Biomes;
using Content.Shared._Mono.CCVar;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Utility;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly HashSet<EntityUid> _unloadOccupants = new();
    private readonly List<Entity<BiomeComponent, MapGridComponent>> _unloadBiomes = new();
    private readonly Dictionary<EntityUid, (Vector2i Chunk, IEnumerator<object?> Steps)> _unloadWork = new();
    private int _nextUnloadBiome;

    private static IEnumerable<Vector2i> ChunkTiles(Vector2i chunk)
    {
        for (var x = chunk.X; x < chunk.X + ChunkSize; x++)
        for (var y = chunk.Y; y < chunk.Y + ChunkSize; y++)
            yield return new Vector2i(x, y);
    }

    private bool HasAnchoredEntity(EntityUid gridUid, MapGridComponent grid, Vector2i indices)
    {
        var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, indices);
        return anchored.MoveNext(out _);
    }

    private IEnumerable<object?> LoadChunk(BiomeComponent biome, EntityUid uid, MapGridComponent grid, Vector2i chunk, Cell[] cells)
    {
        var modified = biome.ModifiedTiles.GetOrNew(chunk);
        if (!biome.LoadedEntities.ContainsKey(chunk) && !biome.LoadedDecals.ContainsKey(chunk))
            biome.UnloadQueue.Enqueue(chunk);
        biome.LastActive[chunk] = _biomeTiming.CurTime;
        var entities = biome.LoadedEntities.GetOrNew(chunk);
        var decals = biome.LoadedDecals.GetOrNew(chunk);
        var compiled = GetCompiledBiome(biome.Layers, biome.Seed);
        var tiles = new List<(Vector2i, Tile)>(cells.Length);
        foreach (var (index, tile, _) in cells)
        {
            if (!tile.IsEmpty && !modified.Contains(index) &&
                (!_mapSystem.TryGetTileRef(uid, grid, index, out var current) || current.Tile.IsEmpty))
                tiles.Add((index, tile));
        }
        if (tiles.Count != 0)
            _mapSystem.SetTiles(uid, grid, tiles);
        yield return null;

        foreach (var (index, natural, prototype) in cells)
        {
            yield return null;
            if (modified.Contains(index) || HasAnchoredEntity(uid, grid, index) ||
                !_mapSystem.TryGetTileRef(uid, grid, index, out var current) || current.Tile.IsEmpty)
                continue;

            var spawn = current.Tile.TypeId == natural.TypeId
                ? prototype
                : NaturalEntity(compiled, index, current.Tile, GetWrapSize((uid, grid)));
            if (spawn == null)
                continue;

            var ent = Spawn(spawn, _mapSystem.GridTileToLocal(uid, grid, index));
            if (_xformQuery.TryGetComponent(ent, out var xform) && !xform.Anchored)
                _transform.AnchorEntity((ent, xform), (uid, grid), index);
            entities[ent] = index;
            biome.EntityChunks[ent] = chunk;
            RecordInitialState(ent, biome);
        }

        if (compiled.HasDecals)
        {
            foreach (var (index, _, _) in cells)
            {
                yield return null;
                if (modified.Contains(index) || HasAnchoredEntity(uid, grid, index) || decals.ContainsValue(index) ||
                    !TryGetDecals(index, biome.Layers, biome.Seed, (uid, grid), out var generated))
                    continue;
                foreach (var decal in generated)
                {
                    var coords = new EntityCoordinates(uid, decal.Position);
                    if (!_decals.TryAddDecal(decal.ID, coords, out var id))
                        continue;
                    decals[id] = _mapSystem.LocalToTile(uid, grid, coords);
                    if (_decals.TryGetDecal(uid, id, out var initial))
                        biome.InitialDecals[id] = _biomeSerialization.CreateCopy(initial, notNullableOverride: true);
                }
            }
        }

        biome.LoadedChunks.Add(chunk);
        biome.LastActive[chunk] = _biomeTiming.CurTime;
        FinishChunk(biome, chunk, modified);
    }

    private static void FinishChunk(BiomeComponent biome, Vector2i chunk, HashSet<Vector2i> modified)
    {
        if (modified.Count == 0)
            biome.ModifiedTiles.Remove(chunk);
    }

    private IEnumerable<object?> UnloadChunk(BiomeComponent biome, EntityUid uid, MapGridComponent grid, Vector2i chunk)
    {
        var modified = biome.ModifiedTiles.GetOrNew(chunk);
        var entities = biome.LoadedEntities.GetOrNew(chunk);
        var decals = biome.LoadedDecals.GetOrNew(chunk);
        biome.LoadedChunks.Remove(chunk);

        PinLooseEntities(uid, grid, chunk, decals, modified);
        yield return null;

        foreach (var (id, index) in decals.ToArray())
        {
            if (!_decals.TryGetDecal(uid, id, out var current) || modified.Contains(index) ||
                !biome.InitialDecals.TryGetValue(id, out var initial) ||
                !_biomeSerialization.DataFieldEquals(current, initial) || !_decals.RemoveDecal(uid, id))
                modified.Add(index);
            biome.InitialDecals.Remove(id);
            decals.Remove(id);
            yield return null;
        }

        foreach (var (ent, index) in entities.ToArray())
        {
            if (!entities.Remove(ent))
                continue;
            biome.EntityChunks.Remove(ent);
            if (modified.Contains(index) || Deleted(ent) || !_xformQuery.TryGetComponent(ent, out var xform) ||
                !xform.Anchored || xform.GridUid != uid || xform.ChildCount != 0 ||
                xform.LocalRotation != Angle.Zero || xform.LocalPosition != _mapSystem.GridTileToLocal(uid, grid, index).Position ||
                !IsPristine(ent, biome))
                modified.Add(index);
            else
                Del(ent);
            biome.InitialState.Remove(ent);
            yield return null;
        }

        var compiled = GetCompiledBiome(biome.Layers, biome.Seed);
        var wrap = GetWrapSize((uid, grid));
        var candidates = new List<(Vector2i Index, Tile Tile)>(ChunkSize * ChunkSize);
        foreach (var index in ChunkTiles(chunk))
        {
            if (!modified.Contains(index))
            {
                var natural = NaturalTile(compiled, index, wrap);
                if (!natural.IsEmpty)
                    candidates.Add((index, natural));
                else
                    modified.Add(index);
            }
            yield return null;
        }

        // Recheck occupants and edits after yielding. Commit once to avoid splitting the grid between tiles.
        PinLooseEntities(uid, grid, chunk, decals, modified);
        var tiles = new List<(Vector2i, Tile)>(candidates.Count);
        foreach (var (index, natural) in candidates)
        {
            if (modified.Contains(index) || HasAnchoredEntity(uid, grid, index) ||
                !_mapSystem.TryGetTileRef(uid, grid, index, out var current) || current.Tile != natural)
                modified.Add(index);
            else
                tiles.Add((index, Tile.Empty));
        }
        if (tiles.Count != 0)
            _mapSystem.SetTiles(uid, grid, tiles);
        biome.LoadedEntities.Remove(chunk);
        biome.LoadedDecals.Remove(chunk);
        biome.LastActive.Remove(chunk);
        FinishChunk(biome, chunk, modified);
    }

    private void PinLooseEntities(EntityUid uid, MapGridComponent grid, Vector2i chunk,
        Dictionary<uint, Vector2i> generated, HashSet<Vector2i> modified)
    {
        var bounds = new Box2((Vector2) chunk * grid.TileSize, (Vector2) (chunk + new Vector2i(ChunkSize, ChunkSize)) * grid.TileSize);
        _unloadOccupants.Clear();
        EntityManager.System<EntityLookupSystem>().GetLocalEntitiesIntersecting(uid, new Box2Rotated(bounds),
            _unloadOccupants, LookupFlags.Uncontained);
        foreach (var ent in _unloadOccupants)
            if (_xformQuery.TryGetComponent(ent, out var xform) && xform.GridUid == uid && !xform.Anchored)
                Pin(xform.Coordinates);
        foreach (var (id, decal) in _decals.GetDecalsIntersecting(uid, bounds))
            if (!generated.ContainsKey(id))
                Pin(new EntityCoordinates(uid, decal.Coordinates));

        void Pin(EntityCoordinates coords)
        {
            var tile = _mapSystem.LocalToTile(uid, grid, coords);
            if (SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize == chunk)
                modified.Add(tile);
        }
    }

    private void ProcessUnloadQueue()
    {
        var budget = Math.Clamp(_configManager.GetCVar(MonoCVars.BiomeUnloadBudget), 0f, 5f);
        if (budget == 0f)
            return;
        var started = Stopwatch.GetTimestamp();
        _unloadBiomes.Clear();
        var query = EntityQueryEnumerator<BiomeComponent, MapGridComponent>();
        while (query.MoveNext(out var uid, out var biome, out var grid))
            if (biome.Enabled)
                _unloadBiomes.Add((uid, biome, grid));

        for (var i = 0; i < _unloadBiomes.Count; i++)
        {
            _nextUnloadBiome %= _unloadBiomes.Count;
            var (uid, biome, grid) = _unloadBiomes[_nextUnloadBiome];
            _nextUnloadBiome = (_nextUnloadBiome + 1) % _unloadBiomes.Count;
            var attempts = Math.Min(64, biome.UnloadQueue.Count);
            while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < budget)
            {
                if (_unloadWork.TryGetValue(uid, out var work))
                {
                    if (work.Steps.MoveNext())
                        continue;
                    work.Steps.Dispose();
                    _unloadWork.Remove(uid);
                    continue;
                }

                if (attempts-- <= 0 || !biome.UnloadQueue.TryDequeue(out var chunk))
                    break;
                if (RecentlyActive(biome, chunk) || _loadingChunks.Contains((uid, chunk)))
                {
                    biome.UnloadQueue.Enqueue(chunk);
                    continue;
                }
                if (biome.LoadedChunks.Contains(chunk) || biome.LoadedEntities.ContainsKey(chunk) || biome.LoadedDecals.ContainsKey(chunk))
                    _unloadWork[uid] = (chunk, UnloadChunk(biome, uid, grid, chunk).GetEnumerator());
            }
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budget)
                return;
        }
    }

    private bool RecentlyActive(BiomeComponent biome, Vector2i chunk) =>
        biome.LastActive.TryGetValue(chunk, out var active) && _biomeTiming.CurTime - active < TimeSpan.FromSeconds(15);
}
