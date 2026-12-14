using System.Linq;
using System.Threading.Tasks;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.CPUJob.JobQueues;
using Robust.Shared.CPUJob.JobQueues.Queues;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly JobQueue _generationQueue = new(0.002);
    private readonly HashSet<BiomeComponent> _generating = new();
    private readonly HashSet<(EntityUid Grid, Vector2i Chunk)> _loadingChunks = new();

    private void QueueGeneration(BiomeComponent biome, EntityUid uid, MapGridComponent grid)
    {
        if (_generating.Contains(biome))
            return;

        var markers = _markerChunks[biome];
        foreach (var (layer, origins) in markers)
            if (biome.LoadedMarkers.TryGetValue(layer, out var loaded))
                origins.RemoveWhere(loaded.Contains);

        var newMarkers = markers.Values.Any(origins => origins.Count > 0);
        var chunks = _activeChunks[biome]
            .Where(pair => newMarkers || !biome.LoadedChunks.Contains(pair.Key) || biome.PendingMarkers.ContainsKey(pair.Key))
            .OrderBy(pair => pair.Value)
            .Select(pair => pair.Key)
            .ToArray();
        if (chunks.Length == 0 && !newMarkers)
            return;

        var job = new GenerationJob(this, uid, biome, grid, chunks, markers);
        _markerChunks.Remove(biome);
        _generating.Add(biome);
        _generationQueue.EnqueueJob(job);
    }

    internal readonly record struct Cell(Vector2i Index, Tile Tile, string? Entity);

    internal static Cell[] SampleChunk(CompiledBiome compiled, float wrap, Vector2i origin)
    {
        var cells = new Cell[ChunkSize * ChunkSize];
        var i = 0;
        foreach (var index in ChunkTiles(origin))
        {
            var tile = NaturalTile(compiled, index, wrap);
            var entity = tile.IsEmpty ? null : NaturalEntity(compiled, index, tile, wrap);
            cells[i++] = new Cell(index, tile, entity);
        }
        return cells;
    }

    private bool NeedsTerrain(BiomeComponent biome, Vector2i chunk) =>
        _activeChunks[biome].ContainsKey(chunk) && !biome.LoadedChunks.Contains(chunk);

    private IEnumerable<object?> ApplyBatch(BiomeComponent biome, EntityUid uid, MapGridComponent grid,
        Vector2i[] chunks, Dictionary<Vector2i, Cell[]>? samples)
    {
        foreach (var chunk in chunks)
        {
            if (!_activeChunks[biome].ContainsKey(chunk))
                continue;

            _loadingChunks.Add((uid, chunk));
            try
            {
                foreach (var step in LoadChunkMarkers(biome, uid, grid, chunk, biome.Seed))
                    yield return step;
                if (samples != null && samples.TryGetValue(chunk, out var cells) && !biome.LoadedChunks.Contains(chunk))
                    foreach (var step in LoadChunk(biome, uid, grid, chunk, cells))
                        yield return step;
            }
            finally
            {
                _loadingChunks.Remove((uid, chunk));
            }
        }
    }

    private sealed class GenerationJob(BiomeSystem system, EntityUid uid, BiomeComponent biome,
        MapGridComponent grid, Vector2i[] chunks, Dictionary<string, HashSet<Vector2i>> markers) : Job<bool>(0.00025)
    {
        private readonly CompiledBiome _compiled = system.GetCompiledBiome(biome.Layers, biome.Seed);
        private readonly float _wrap = system.GetWrapSize((uid, grid));

        private bool Current => biome.Running && grid.Running && biome.Enabled &&
            _compiled == system.GetCompiledBiome(biome.Layers, biome.Seed) && _wrap == system.GetWrapSize((uid, grid));

        protected override async Task<bool> Process()
        {
            try
            {
                var preparation = system.LoadPointsOfInterest(biome, uid, grid, chunks)
                    .Concat(system.BuildMarkerChunks(biome, uid, grid, _compiled.Seed, markers));
                if (!Current || !await Apply(preparation))
                    return false;

                foreach (var batch in chunks.Chunk(16))
                {
                    var needed = batch.Where(c => system.NeedsTerrain(biome, c)).ToArray();
                    var samples = needed.Length == 0 ? null : await WaitAsyncTask(SampleBatch(_compiled, _wrap, needed));
                    if (!Current || !await Apply(system.ApplyBatch(biome, uid, grid, batch, samples)))
                        return false;
                }
                return true;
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

        private static Task<Dictionary<Vector2i, Cell[]>> SampleBatch(CompiledBiome compiled, float wrap, Vector2i[] chunks) =>
            Task.Run(() => chunks.ToDictionary(c => c, c => SampleChunk(compiled, wrap, c)));
    }

    private void OnBiomeRemove(Entity<BiomeComponent> ent, ref ComponentRemove args)
    {
        _activeChunks.Remove(ent.Comp);
        _markerChunks.Remove(ent.Comp);
        if (_unloadWork.Remove(ent.Owner, out var unload))
            unload.Steps.Dispose();
    }
}
