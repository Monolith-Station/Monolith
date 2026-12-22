using System.Linq;
using System.Threading.Tasks;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.CPUJob.JobQueues;
using Robust.Shared.CPUJob.JobQueues.Queues;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly JobQueue _generationQueue = new(0.002);
    private readonly HashSet<BiomeComponent> _generating = new();
    private const int BatchSize = 16;

    private bool CanQueueGeneration(BiomeComponent biome) =>
        !_generating.Contains(biome) && biome.LoadingChunks.Count < 2 * BatchSize;

    private void QueueGeneration(BiomeComponent biome, EntityUid uid, MapGridComponent grid)
    {
        if (!CanQueueGeneration(biome))
            return;

        var markers = _markerChunks[biome];
        foreach (var (layer, origins) in markers)
            if (biome.LoadedMarkers.TryGetValue(layer, out var loaded))
                origins.RemoveWhere(loaded.Contains);

        var newMarkers = markers.Values.Any(origins => origins.Count > 0);
        var chunks = _activeChunks[biome]
            .Where(pair => !biome.LoadingChunks.Contains(pair.Key) &&
                (newMarkers || !biome.LoadedChunks.Contains(pair.Key) || biome.PendingMarkers.ContainsKey(pair.Key)))
            .OrderBy(pair => pair.Value)
            .Take(Math.Min(BatchSize, 2 * BatchSize - biome.LoadingChunks.Count))
            .Select(pair => pair.Key)
            .ToArray();
        if (chunks.Length == 0 && !newMarkers)
            return;

        var job = new GenerationJob(this, uid, biome, grid, chunks, markers);
        _markerChunks.Remove(biome);
        _generating.Add(biome);
        biome.LoadingChunks.UnionWith(chunks);
        _generationQueue.EnqueueJob(job);
    }

    private static void ReleaseChunks(BiomeComponent biome, Vector2i[] chunks) =>
        biome.LoadingChunks.ExceptWith(chunks);

    private bool NeedsTerrain(BiomeComponent biome, Vector2i chunk) =>
        _activeChunks[biome].ContainsKey(chunk) && !biome.LoadedChunks.Contains(chunk);

    private IEnumerable<object?> PlaceBatch(BiomeComponent biome, EntityUid uid, MapGridComponent grid,
        Vector2i[] chunks, Dictionary<Vector2i, GeneratedChunk> samples,
        List<(Vector2i Origin, GeneratedChunk Cells)> pending)
    {
        var active = _activeChunks[biome];
        foreach (var chunk in chunks)
        {
            if (!active.ContainsKey(chunk))
                continue;
            foreach (var step in LoadChunkMarkers(biome, uid, grid, chunk, biome.Seed))
                yield return step;
            if (!samples.TryGetValue(chunk, out var cells) || !NeedsTerrain(biome, chunk))
                continue;

            PlaceGround(biome, uid, grid, chunk, cells.Tiles);
            pending.Add((chunk, cells));
            yield return null;
        }
    }

    private IEnumerable<object?> PopulateBatch(BiomeComponent biome, EntityUid uid, MapGridComponent grid,
        List<(Vector2i Origin, GeneratedChunk Cells)> pending)
    {
        var active = _activeChunks[biome];
        foreach (var (chunk, cells) in pending)
        {
            using var steps = PopulateChunk(biome, uid, grid, chunk, cells).GetEnumerator();
            while (active.ContainsKey(chunk) && steps.MoveNext())
                yield return null;
        }
    }

    private bool HasAnchoredEntity(EntityUid gridUid, MapGridComponent grid, Vector2i indices)
    {
        var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, indices);
        return anchored.MoveNext(out _);
    }

    private void PlaceGround(BiomeComponent biome, EntityUid uid, MapGridComponent grid, Vector2i chunk, Tile[] tiles)
    {
        if (!biome.LoadedEntities.ContainsKey(chunk) && !biome.LoadedDecals.ContainsKey(chunk))
            biome.UnloadQueue.Enqueue(chunk);
        biome.LastActive[chunk] = _biomeTiming.CurTime;
        biome.LoadedEntities.GetOrNew(chunk);
        var changes = new List<(Vector2i, Tile)>(CellCount);
        AddGroundTiles(biome, grid, chunk, tiles, changes);
        WriteGround(uid, biome, grid, changes, GroundWrite.Generate);
    }

    private IEnumerable<object?> PopulateChunk(BiomeComponent biome, EntityUid uid, MapGridComponent grid,
        Vector2i chunk, GeneratedChunk cells)
    {
        var modified = biome.ModifiedTiles.GetOrNew(chunk);
        var entities = biome.LoadedEntities[chunk];
        var decals = biome.LoadedDecals.GetOrNew(chunk);
        var compiled = GetCompiledBiome(biome.Layers, biome.Seed);
        for (var i = 0; i < CellCount; i++)
        {
            yield return null;
            var index = CellIndex(chunk, i);
            if (modified.Contains(index) || !_mapSystem.TryGetTileRef(uid, grid, index, out var current) || current.Tile.IsEmpty)
                continue;

            var spawn = current.Tile.TypeId == cells.Tiles[i].TypeId
                ? cells.Entities?[i]
                : NaturalEntity(compiled, index, current.Tile, GetWrapSize((uid, grid)));
            if (spawn == null || HasAnchoredEntity(uid, grid, index))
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
            for (var i = 0; i < CellCount; i++)
            {
                yield return null;
                var index = CellIndex(chunk, i);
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

    private sealed class GenerationJob(BiomeSystem system, EntityUid uid, BiomeComponent biome,
        MapGridComponent grid, Vector2i[] chunks, Dictionary<string, HashSet<Vector2i>> markers) : Job<bool>(0.00025)
    {
        private readonly BiomeSampler _sampler = system.GetSampler(biome, (uid, grid));

        private bool Current => biome.Running && grid.Running && biome.Enabled &&
            _sampler == system.GetSampler(biome, (uid, grid));

        protected override async Task<bool> Process()
        {
            var pending = new List<(Vector2i, GeneratedChunk)>(chunks.Length);
            try
            {
                if (!await LoadGround(pending))
                    return false;

                return await Apply(system.PopulateBatch(biome, uid, grid, pending));
            }
            finally
            {
                ReleaseChunks(biome, chunks);
            }
        }

        private async ValueTask<bool> LoadGround(List<(Vector2i, GeneratedChunk)> pending)
        {
            try
            {
                if (!Current)
                    return false;

                var needed = chunks.Where(c => system.NeedsTerrain(biome, c)).ToArray();
                var sampling = system.GenerateBatch(_sampler, needed, populate: true);
                var preparation = system.LoadPointsOfInterest(biome, uid, grid, chunks)
                    .Concat(system.BuildMarkerChunks(biome, uid, grid, _sampler.Compiled.Seed, markers));
                if (!await Apply(preparation))
                    return false;

                var samples = sampling.IsCompletedSuccessfully ? await sampling : await WaitAsyncTask(sampling);
                return Current && await Apply(system.PlaceBatch(biome, uid, grid, chunks, samples, pending));
            }
            finally
            {
                system._generating.Remove(biome);
            }
        }

        private async ValueTask<bool> Apply(IEnumerable<object?> steps)
        {
            foreach (var _ in steps)
            {
                var pause = SuspendIfOutOfTime();
                if (pause.IsCompletedSuccessfully)
                    continue;
                await pause;
                if (!Current)
                    return false;
            }
            return true;
        }
    }
}
