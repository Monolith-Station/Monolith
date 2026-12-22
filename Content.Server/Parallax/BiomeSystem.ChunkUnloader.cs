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
                if (RecentlyActive(biome, chunk) || biome.LoadingChunks.Contains(chunk))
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
        var cached = biome.NaturalTiles.GetValueOrDefault(chunk);
        for (var i = 0; i < CellCount; i++)
        {
            var index = CellIndex(chunk, i);
            if (!modified.Contains(index))
            {
                var natural = cached?[i] ?? NaturalTile(compiled, index, wrap);
                if (!natural.IsEmpty)
                    candidates.Add((index, natural));
                else
                    modified.Add(index);
            }
            yield return null;
        }

        PinLooseEntities(uid, grid, chunk, decals, modified);
        var tiles = new List<(Vector2i, Tile)>(candidates.Count);
        foreach (var (index, natural) in candidates)
        {
            if (modified.Contains(index) || HasAnchoredEntity(uid, grid, index) ||
                !_mapSystem.TryGetTileRef(uid, grid, index, out var current) || current.Tile != natural)
                modified.Add(index);
            else if (!_atmos.IsRoofed(uid, index))
                tiles.Add((index, Tile.Empty));
        }
        WriteGround(uid, biome, grid, tiles, GroundWrite.Unload);
        biome.NaturalTiles.Remove(chunk);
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
}
