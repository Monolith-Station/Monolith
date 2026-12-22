using System.Threading.Tasks;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Map.Components;
using Robust.Shared.Random;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly List<(EntityUid Map, Vector2i Origin)> _pruneOrder = new();
    private Task<List<PruneChunk>>? _pruning;
    private TimeSpan _nextPrune;

    private readonly record struct PruneChunk(EntityUid Map, Vector2i Origin, BiomeSampler Sampler,
        GroundChunk Before, GroundChunk After);

    private void UpdatePruning()
    {
        if (_pruning is { } job)
        {
            if (!job.IsCompleted)
                return;

            _pruning = null;
            foreach (var (map, origin, sampler, before, after) in job.GetAwaiter().GetResult())
            {
                if (TryPruneTarget(map, origin, out var biome, out var current) && current == sampler &&
                    biome.Ground![origin] == before)
                    biome.Ground[origin] = after;
            }
        }

        if (_biomeTiming.CurTime < _nextPrune)
            return;

        _nextPrune = _biomeTiming.CurTime + TimeSpan.FromSeconds(0.5);
        if (_pruneOrder.Count == 0)
        {
            var query = EntityQueryEnumerator<BiomeComponent>();
            while (query.MoveNext(out var map, out var biome))
            {
                if (biome.Ground == null)
                    continue;
                foreach (var (origin, chunk) in biome.Ground)
                    if (chunk.Overrides != null)
                        _pruneOrder.Add((map, origin));
            }
            _random.Shuffle(_pruneOrder);

        }

        var batch = new List<PruneChunk>();
        for (var i = 0; i < 32 && _pruneOrder.Count > 0; i++)
        {
            var (map, origin) = _pruneOrder[^1];
            _pruneOrder.RemoveAt(_pruneOrder.Count - 1);
            if (TryPruneTarget(map, origin, out var biome, out var sampler))
                batch.Add(new PruneChunk(map, origin, sampler, biome.Ground![origin], default));
        }
        if (_pruneOrder.Count == 0)
            _nextPrune += TimeSpan.FromSeconds(30);
        if (batch.Count > 0)
            _pruning = Task.Run(() => Prune(batch));
    }

    private bool TryPruneTarget(EntityUid map, Vector2i origin, out BiomeComponent biome, out BiomeSampler sampler)
    {
        sampler = default;
        if (!_biomeQuery.TryComp(map, out biome!) || !biome.Enabled || biome.Ground == null ||
            !biome.Ground.TryGetValue(origin, out var chunk) || chunk.Overrides == null ||
            biome.LoadedChunks.Contains(origin) || biome.LoadedEntities.ContainsKey(origin) ||
            biome.LoadedDecals.ContainsKey(origin) || biome.LoadingChunks.Contains(origin) ||
            _activeChunks.GetValueOrDefault(biome)?.ContainsKey(origin) == true ||
            !TryComp<MapGridComponent>(map, out var grid))
            return false;

        sampler = GetSampler(biome, (map, grid));
        return true;
    }

    private static List<PruneChunk> Prune(List<PruneChunk> batch)
    {
        var results = new List<PruneChunk>();
        foreach (var item in batch)
        {
            var (natural, overrides) = item.Before;
            if (overrides == null)
                continue;
            var remaining = overrides;
            foreach (var (offset, tile) in overrides)
            {
                if (tile.IsEmpty || item.Sampler.GetTile(CellIndex(item.Origin, offset)) != tile)
                    continue;
                if (remaining == overrides)
                    remaining = new(overrides);
                remaining.Remove(offset);
                natural |= 1UL << offset;
            }
            if (natural != item.Before.Natural)
                results.Add(item with { After = new GroundChunk(natural, remaining.Count == 0 ? null : remaining) });
        }
        return results;
    }
}
