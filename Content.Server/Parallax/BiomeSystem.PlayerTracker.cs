using System.Numerics;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Markers;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Utility;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private const float DefaultLoadRange = 16f;
    private float _loadRange = DefaultLoadRange;

    private readonly Dictionary<BiomeComponent, Dictionary<Vector2i, float>> _activeChunks = new();
    private readonly Dictionary<BiomeComponent, Dictionary<string, HashSet<Vector2i>>> _markerChunks = new();
    private readonly HashSet<EntityUid> _handledEntities = new();
    private readonly Dictionary<EntityUid, (Vector2 Position, bool Fast)> _lastView = new();
    private readonly List<EntityUid> _lostViewers = new();

    private void SetLoadRange(float range) => _loadRange = MathF.Ceiling(range / ChunkSize) * ChunkSize;

    private void RefreshChunkRequests()
    {
        _handledEntities.Clear();
        foreach (var active in _activeChunks.Values)
            active.Clear();

        var biomes = AllEntityQuery<BiomeComponent>();
        while (biomes.MoveNext(out var biome))
        {
            _activeChunks.GetOrNew(biome);
            _markerChunks.GetOrNew(biome);
        }
        ProcessPlayerChunkRequests();

        var grids = AllEntityQuery<BiomeComponent, MapGridComponent>();
        while (grids.MoveNext(out var uid, out var biome, out var grid))
        {
            if (biome.LifeStage != ComponentLifeStage.Running || !biome.Enabled)
                continue;

            var active = _activeChunks[biome];
            if (_unloadWork.TryGetValue(uid, out var unload) && active.ContainsKey(unload.Chunk))
            {
                unload.Steps.Dispose();
                _unloadWork.Remove(uid);
                biome.UnloadQueue.Enqueue(unload.Chunk);
            }

            foreach (var chunk in active.Keys)
                if (biome.LoadedChunks.Contains(chunk) || biome.LoadedEntities.ContainsKey(chunk))
                    biome.LastActive[chunk] = _biomeTiming.CurTime;

            QueueGeneration(biome, uid, grid);
        }
    }

    private void ProcessPlayerChunkRequests()
    {
        foreach (var session in Filter.GetAllPlayers(_playerManager))
        {
            if (session.AttachedEntity is { } player)
                Track(player);
            foreach (var viewer in session.ViewSubscriptions)
                Track(viewer);
        }

        _lostViewers.Clear();
        foreach (var uid in _lastView.Keys)
            if (!_handledEntities.Contains(uid))
                _lostViewers.Add(uid);
        foreach (var uid in _lostViewers)
            _lastView.Remove(uid);
    }

    private void Track(EntityUid viewer)
    {
        if (!_handledEntities.Add(viewer) || !_xformQuery.TryGetComponent(viewer, out var xform) ||
            !_biomeQuery.TryGetComponent(xform.MapUid, out var biome) || !biome.Enabled)
            return;

        var position = _transform.GetWorldPosition(xform);
        var step = _lastView.TryGetValue(viewer, out var last) ? position - last.Position : Vector2.Zero;
        var fast = step.LengthSquared() >= ChunkSize * ChunkSize / 4f;
        _lastView[viewer] = (position, fast);

        var ahead = fast ? Vector2.Normalize(step) * (ChunkSize / 2f) : step;
        var range = fast || last.Fast ? MathF.Min(ChunkSize, _loadRange) : _loadRange;
        var active = _activeChunks[biome];
        var enumerator = new ChunkIndicesEnumerator(fast ? position + ahead : position, range, ChunkSize);
        while (enumerator.MoveNext(out var indices))
        {
            var origin = indices.Value * ChunkSize;
            var distance = ChunkDistance(position + ahead, origin);
            if (!active.TryGetValue(origin, out var previous) || distance < previous)
                active[origin] = distance;
        }

        if (!CanQueueGeneration(biome))
            return;

        foreach (var layer in biome.MarkerLayers)
            AddMarkerChunksInRange(biome, position, ProtoManager.Index(layer));
    }

    private void AddMarkerChunksInRange(BiomeComponent biome, Vector2 worldPos, IBiomeMarkerLayer layer)
    {
        var loadArea = new Box2(0, 0, layer.Size, layer.Size);
        var halfLayer = new Vector2(layer.Size / 2f);

        var enumerator = new ChunkIndicesEnumerator(loadArea.Translated(worldPos - halfLayer), layer.Size);

        while (enumerator.MoveNext(out var chunkOrigin))
        {
            var lay = _markerChunks[biome].GetOrNew(layer.ID);
            lay.Add(chunkOrigin.Value * layer.Size);
        }
    }
}
