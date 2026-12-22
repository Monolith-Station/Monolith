using System.Numerics;
using Content.Shared.Parallax.Biomes.Layers;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Serialization;
using Robust.Shared.Threading;
using Robust.Shared.Timing;

namespace Content.Shared.Parallax.Biomes;

public abstract partial class SharedBiomeSystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private IParallelManager _parallel = default!;
    [Dependency] protected IGameTiming _biomeTiming = default!;

    private readonly List<Vector2i> _toSample = new();

    private void InitializeNetworking()
    {
        SubscribeLocalEvent<BiomeComponent, ComponentGetState>(OnGetState);
        if (!_net.IsClient)
            return;

        SubscribeLocalEvent<BiomeComponent, ComponentHandleState>(OnHandleState);
        SubscribeLocalEvent<BiomeComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<BiomeComponent, TileChangedEvent>(OnTilesChanged);
    }

    protected void RecordChange(BiomeComponent biome, Vector2i origin)
    {
        const int limit = 8192;
        var changes = biome.GroundChanges;
        var tick = _biomeTiming.CurTick;
        if (changes.Count > 0 && changes[^1] == (tick, origin))
            return;
        if (changes.Count == limit)
        {
            biome.FullStateTick = changes[limit / 2 - 1].Tick;
            changes.RemoveRange(0, limit / 2);
        }
        changes.Add((tick, origin));
    }

    private void OnGetState(Entity<BiomeComponent> ent, ref ComponentGetState args)
    {
        var biome = ent.Comp;
        if (biome.Ground == null || args.FromTick <= biome.CreationTick || args.FromTick <= biome.FullStateTick)
        {
            args.State = new BiomeState(biome.Enabled, biome.Seed, biome.TerrainRevision, new(biome.Layers),
                biome.Ground == null ? null : new(biome.Ground));
            return;
        }

        var chunks = new Dictionary<Vector2i, GroundChunk>();
        var changes = biome.GroundChanges;
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var (tick, origin) = changes[i];
            if (tick < args.FromTick)
                break;
            chunks.TryAdd(origin, biome.Ground.GetValueOrDefault(origin));
        }
        args.State = new BiomeDelta(biome.Enabled, chunks);
    }

    private void OnHandleState(Entity<BiomeComponent> ent, ref ComponentHandleState args)
    {
        var biome = ent.Comp;
        if (args.Current is BiomeDelta delta)
        {
            biome.Enabled = delta.Enabled;
            ReconcileGround(ent, delta.Chunks, false);
            return;
        }
        if (args.Current is not BiomeState state)
            return;

        var reuse = biome.Ground != null && state.Ground != null && biome.Seed == state.Seed &&
            biome.TerrainRevision == state.Revision;
        biome.Enabled = state.Enabled;
        if (!reuse)
        {
            if (ent.Owner == _ground)
                ClearTerrain();
            biome.Seed = state.Seed;
            biome.TerrainRevision = state.Revision;
            biome.Layers = new(state.Layers);
        }

        if (state.Ground == null)
            return;

        if (!HasComp<MapGridComponent>(ent))
            AddComp(ent.Owner, new MapGridComponent { NetSyncEnabled = false });
        if (!biome.Running)
        {
            biome.Ground = new(state.Ground);
            return;
        }

        biome.Ground ??= new();
        ReconcileGround(ent, state.Ground, true, reuse);
    }

    private void OnStartup(Entity<BiomeComponent> ent, ref ComponentStartup args)
    {
        if (ent.Comp.Ground is { } ground)
            ReconcileGround(ent, ground, true, false);
    }

    private sealed class GroundJob(BiomeSampler sampler, List<Vector2i> indices, int workers) : IParallelBulkRobustJob
    {
        public readonly Tile[] Tiles = new Tile[indices.Count];
        public int BatchSize => Math.Max(64, (indices.Count + workers - 1) / workers);
        public int MinimumBatchParallel => 1;

        public void ExecuteRange(int startIndex, int endIndex)
        {
            var samples = new float[sampler.Compiled.AllLayers.Count];
            for (var i = startIndex; i < endIndex; i++)
            {
                Array.Fill(samples, float.NaN);
                Tiles[i] = NaturalTile(sampler.Compiled, indices[i], sampler.Wrap, samples);
            }
        }
    }

    private void ReconcileGround(Entity<BiomeComponent> ent, Dictionary<Vector2i, GroundChunk> chunks,
        bool full, bool reuse = true)
    {
        RestoreEdits(ent);
        var grid = Comp<MapGridComponent>(ent);
        var sampler = GetSampler(ent.Comp, (ent.Owner, grid));
        var known = ent.Comp.Ground!;
        if (ent.Comp.AppliedWrap != sampler.Wrap)
        {
            if (ent.Owner == _ground)
                ClearTerrain();
            reuse = false;
            ent.Comp.AppliedWrap = sampler.Wrap;
        }

        _changes.Clear();
        _toSample.Clear();
        if (full)
        {
            foreach (var (origin, previous) in known)
            {
                if (chunks.ContainsKey(origin))
                    continue;
                known.Remove(origin);
                Apply(origin, previous, default);
            }
        }

        foreach (var (origin, chunk) in chunks)
        {
            var previous = known.GetValueOrDefault(origin);
            if (chunk.Empty)
                known.Remove(origin);
            else
                known[origin] = chunk;
            Apply(origin, previous, chunk);
        }

        if (_toSample.Count != 0)
        {
            var job = new GroundJob(sampler, _toSample, WorkerCount);
            _parallel.ProcessNow(job, _toSample.Count);
            for (var i = 0; i < _toSample.Count; i++)
                Set(_toSample[i], job.Tiles[i]);
        }
        _mapSystem.SetTiles(ent.Owner, grid, _changes);

        void Apply(Vector2i origin, GroundChunk previous, GroundChunk chunk)
        {
            var mask = reuse ? previous.Natural ^ chunk.Natural : previous.Natural | chunk.Natural;
            if (previous.Overrides != null)
                foreach (var offset in previous.Overrides.Keys)
                    mask |= 1UL << offset;
            if (chunk.Overrides != null)
                foreach (var offset in chunk.Overrides.Keys)
                    mask |= 1UL << offset;
            if (mask == 0)
                return;

            var preview = ent.Comp.NaturalTiles.GetValueOrDefault(origin);
            for (; mask != 0; mask &= mask - 1)
            {
                var i = (byte) BitOperations.TrailingZeroCount(mask);
                var index = CellIndex(origin, i);
                if (chunk.Overrides != null && chunk.Overrides.TryGetValue(i, out var tile))
                    Set(index, tile);
                else if (preview != null)
                    Set(index, preview[i]);
                else if ((chunk.Natural & (1UL << i)) != 0)
                    _toSample.Add(index);
                else
                    Set(index, Tile.Empty);
            }
        }

        void Set(Vector2i index, Tile tile)
        {
            _mapSystem.TryGetTile(grid, index, out var current);
            if (current != tile)
                _changes.Add((index, tile));
        }
    }

    [Serializable, NetSerializable]
    private sealed class BiomeState(bool enabled, int seed, uint revision, List<IBiomeLayer> layers,
        Dictionary<Vector2i, GroundChunk>? ground) : ComponentState
    {
        public bool Enabled = enabled;
        public readonly int Seed = seed;
        public readonly uint Revision = revision;
        public readonly List<IBiomeLayer> Layers = layers;
        public readonly Dictionary<Vector2i, GroundChunk>? Ground = ground;
    }

    [Serializable, NetSerializable]
    private sealed class BiomeDelta(bool enabled, Dictionary<Vector2i, GroundChunk> chunks)
        : ComponentState, IComponentDeltaState<BiomeState>
    {
        public readonly bool Enabled = enabled;
        public readonly Dictionary<Vector2i, GroundChunk> Chunks = chunks;

        public void ApplyToFullState(BiomeState state)
        {
            state.Enabled = Enabled;
            foreach (var (origin, chunk) in Chunks)
            {
                if (chunk.Empty)
                    state.Ground!.Remove(origin);
                else
                    state.Ground![origin] = chunk;
            }
        }

        public BiomeState CreateNewFullState(BiomeState state)
        {
            var copy = new BiomeState(Enabled, state.Seed, state.Revision, state.Layers, new(state.Ground!));
            ApplyToFullState(copy);
            return copy;
        }
    }
}
