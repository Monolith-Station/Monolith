using System.Numerics;
using System.Threading.Tasks;
using Content.Shared._Mono.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared.Parallax.Biomes;

public abstract partial class SharedBiomeSystem
{
    [Dependency] private IConfigurationManager _biomeConfig = default!;

    private readonly Queue<ChunkBatch> _sampling = new();
    private int _runningWorkers;
    private int _workerLimit;
    private int WorkerCount => Math.Clamp(_biomeConfig.GetCVar(MonoCVars.BiomeWorkers),
        1, Math.Min(Environment.ProcessorCount, MonoCVars.MaxBiomeWorkers));

    public const int CellCount = ChunkSize * ChunkSize;
    public static Vector2i ChunkOrigin(Vector2i index) => SharedMapSystem.GetChunkIndices(index, ChunkSize) * ChunkSize;
    public static Vector2i CellIndex(Vector2i origin, int i) => origin + new Vector2i(i / ChunkSize, i % ChunkSize);
    protected static byte CellOffset(Vector2i local) => (byte) (local.X * ChunkSize + local.Y);

    protected static float ChunkDistance(Vector2 position, Vector2i origin) =>
        Vector2.DistanceSquared(position, (Vector2) origin + new Vector2(ChunkSize / 2f));

    public BiomeSampler GetSampler(BiomeComponent biome, Entity<MapGridComponent> grid) =>
        new(GetCompiledBiome(biome.Layers, biome.Seed), GetWrapSize(grid));

    public readonly record struct BiomeSampler(CompiledBiome Compiled, float Wrap)
    {
        public Tile GetTile(Vector2i index) => NaturalTile(Compiled, index, Wrap);

        public Tile[] GetTileGrid(Vector2i index, float[]? samples = null) =>
            GenerateChunk(this, ChunkOrigin(index), populate: false, samples).Tiles;

        internal CompiledBiomeLayer? GetTileLayer(Vector2i index, float[]? samples)
        {
            var real = new NoRealTiles();
            return CompiledBiome.TryGetTileLayer(Compiled.Layers, index, ref real, out var layer, out _, Wrap, samples)
                ? layer : null;
        }
    }

    public readonly record struct GeneratedChunk(Tile[] Tiles, string?[]? Entities);

    public static GeneratedChunk GenerateChunk(BiomeSampler biome, Vector2i origin, bool populate, float[]? samples = null)
    {
        samples ??= new float[biome.Compiled.AllLayers.Count];
        var tiles = new Tile[CellCount];
        string?[]? entities = null;
        for (var i = 0; i < CellCount; i++)
        {
            var index = CellIndex(origin, i);
            Array.Fill(samples, float.NaN);
            var tile = tiles[i] = NaturalTile(biome.Compiled, index, biome.Wrap, samples);
            if (populate && !tile.IsEmpty && NaturalEntity(biome.Compiled, index, tile, biome.Wrap, samples) is { } prototype)
                (entities ??= new string?[CellCount])[i] = prototype;
        }
        return new GeneratedChunk(tiles, entities);
    }

    private sealed class ChunkBatch(BiomeSampler sampler, Vector2i[] origins, bool populate)
    {
        public readonly BiomeSampler Sampler = sampler;
        public readonly Vector2i[] Origins = origins;
        public readonly bool Populate = populate;
        public readonly Dictionary<Vector2i, GeneratedChunk> Result = new(origins.Length);
        public readonly TaskCompletionSource<Dictionary<Vector2i, GeneratedChunk>> Done = new();
        public int Next;
    }

    protected Task<Dictionary<Vector2i, GeneratedChunk>> GenerateBatch(BiomeSampler sampler,
        Vector2i[] origins, bool populate)
    {
        var batch = new ChunkBatch(sampler, origins, populate);
        if (origins.Length == 0)
            return Task.FromResult(batch.Result);

        var limit = WorkerCount;
        lock (_sampling)
        {
            _sampling.Enqueue(batch);
            _workerLimit = limit;
            var target = Math.Min(limit, _runningWorkers + origins.Length);
            while (_runningWorkers < target)
            {
                _runningWorkers++;
                _ = Task.Run(SampleChunks);
            }
        }
        return batch.Done.Task;
    }

    private void SampleChunks()
    {
        float[] samples = [];
        while (true)
        {
            ChunkBatch batch;
            Vector2i origin;
            lock (_sampling)
            {
                if (_runningWorkers > _workerLimit || _sampling.Count == 0)
                {
                    _runningWorkers--;
                    return;
                }

                batch = _sampling.Peek();
                origin = batch.Origins[batch.Next++];
                if (batch.Next == batch.Origins.Length)
                    _sampling.Dequeue();
            }

            try
            {
                if (samples.Length < batch.Sampler.Compiled.AllLayers.Count)
                    samples = new float[batch.Sampler.Compiled.AllLayers.Count];
                var chunk = batch.Populate
                    ? GenerateChunk(batch.Sampler, origin, populate: true, samples)
                    : new GeneratedChunk(batch.Sampler.GetTileGrid(origin, samples), null);
                lock (batch.Result)
                {
                    batch.Result.Add(origin, chunk);
                    if (batch.Result.Count < batch.Origins.Length)
                        continue;
                }
                batch.Done.SetResult(batch.Result);
            }
            catch (Exception error)
            {
                batch.Done.TrySetException(error);
            }
        }
    }

    protected void AddGroundTiles(BiomeComponent biome, MapGridComponent grid, Vector2i origin,
        Tile[] tiles, List<(Vector2i, Tile)> changes)
    {
        biome.NaturalTiles[origin] = tiles;
        var modified = biome.ModifiedTiles.GetValueOrDefault(origin);
        var known = biome.Ground?.GetValueOrDefault(origin) ?? default;
        for (byte i = 0; i < CellCount; i++)
        {
            var index = CellIndex(origin, i);
            if (!tiles[i].IsEmpty && !known.Recorded(i) && modified?.Contains(index) != true &&
                (!_mapSystem.TryGetTile(grid, index, out var current) || current.IsEmpty))
                changes.Add((index, tiles[i]));
        }
    }

    protected void WriteGround(EntityUid uid, BiomeComponent biome, MapGridComponent grid,
        List<(Vector2i, Tile)> tiles, GroundWrite mode)
    {
        if (tiles.Count == 0)
            return;

        var previous = biome.WriteMode;
        biome.WriteMode = mode;
        try
        {
            _mapSystem.SetTiles(uid, grid, tiles);
        }
        finally
        {
            biome.WriteMode = previous;
        }
    }
}
