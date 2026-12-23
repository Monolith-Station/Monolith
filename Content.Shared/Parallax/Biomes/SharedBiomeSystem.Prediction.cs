using System.Numerics;
using System.Threading.Tasks;
using Content.Shared._CE.ZLevels.Core.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Enumerators;

namespace Content.Shared.Parallax.Biomes;

public abstract partial class SharedBiomeSystem
{
    private readonly List<Vector2i> _missing = new();
    private readonly List<(Vector2i, Tile)> _changes = new();
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, Tile>> _rollback = new();
    private Task<Dictionary<Vector2i, GeneratedChunk>>? _pending;
    private EntityUid _ground;
    private BiomeSampler _preview;
    private Vector2 _lastPosition;

    private void OnTilesChanged(Entity<BiomeComponent> ent, ref TileChangedEvent args)
    {
        if (!_biomeTiming.InPrediction || ent.Comp.Ground == null)
            return;

        if (!_rollback.TryGetValue(ent, out var edits))
            _rollback[ent] = edits = new();
        foreach (var change in args.Changes)
            edits.TryAdd(change.GridIndices, change.OldTile);
    }

    private void RestoreEdits(EntityUid uid)
    {
        if (!_rollback.Remove(uid, out var edits) || !TryComp<MapGridComponent>(uid, out var grid))
            return;

        _changes.Clear();
        foreach (var (index, tile) in edits)
            _changes.Add((index, tile));
        _mapSystem.SetTiles(uid, grid, _changes);
    }

    protected void PredictTerrain(MapCoordinates eye, bool enabled)
    {
        foreach (var map in _rollback.Keys)
            RestoreEdits(map);

        var uid = _mapSystem.GetMapOrInvalid(eye.MapId);
        while (!HasComp<CEZGroundLayerComponent>(uid) && TryComp<CEZMapComponent>(uid, out var level) &&
               level.MapBelow is { } below && TryComp<CEZMapComponent>(below, out var next) && next.Depth < level.Depth)
            uid = below;

        if (!enabled || !HasComp<CEZGroundLayerComponent>(uid) ||
            !TryComp<BiomeComponent>(uid, out var biome) || !biome.Enabled ||
            biome.Ground == null || !TryComp<MapGridComponent>(uid, out var grid))
        {
            ClearTerrain();
            return;
        }

        var sampler = GetSampler(biome, (uid, grid));
        if (uid != _ground || sampler != _preview)
        {
            ClearTerrain();
            _ground = uid;
            _preview = sampler;
            _lastPosition = eye.Position;
        }

        var step = eye.Position - _lastPosition;
        _lastPosition = eye.Position;
        var center = eye.Position + (step.LengthSquared() > 16 ? Vector2.Normalize(step) * ChunkSize : step * 2);
        var bounds = Box2.CenteredAround(center, new Vector2(64));
        var keep = bounds.Enlarged(ChunkSize * 2);
        _changes.Clear();
        foreach (var origin in biome.NaturalTiles.Keys)
        {
            if (keep.Contains(origin))
                continue;
            Evict(biome, origin);
            biome.NaturalTiles.Remove(origin);
        }

        if (_pending is { IsCompleted: true } done)
        {
            _pending = null;
            foreach (var (origin, cells) in done.GetAwaiter().GetResult())
            {
                if (!keep.Contains(origin))
                    continue;
                AddGroundTiles(biome, grid, origin, cells.Tiles, _changes);
            }
        }
        _mapSystem.SetTiles(uid, grid, _changes);

        if (_pending != null)
            return;

        _missing.Clear();
        var chunks = new ChunkIndicesEnumerator(bounds, ChunkSize);
        while (chunks.MoveNext(out var chunk))
        {
            var origin = chunk.Value * ChunkSize;
            if (!biome.NaturalTiles.ContainsKey(origin) && biome.Ground.GetValueOrDefault(origin).Natural != ulong.MaxValue)
                _missing.Add(origin);
        }
        if (_missing.Count == 0)
            return;

        _missing.Sort((a, b) => ChunkDistance(center, a).CompareTo(ChunkDistance(center, b)));
        var work = new Vector2i[Math.Min(12, _missing.Count)];
        _missing.CopyTo(0, work, 0, work.Length);
        _pending = GenerateBatch(sampler, work, populate: false);
    }

    private void Evict(BiomeComponent biome, Vector2i origin)
    {
        var chunk = biome.Ground!.GetValueOrDefault(origin);
        for (byte i = 0; i < CellCount; i++)
            if (!chunk.Recorded(i))
                _changes.Add((CellIndex(origin, i), Tile.Empty));
    }

    private void ClearTerrain()
    {
        if (_ground == EntityUid.Invalid)
            return;

        if (TryComp<MapGridComponent>(_ground, out var grid) && TryComp<BiomeComponent>(_ground, out var biome) && biome.Ground != null)
        {
            _changes.Clear();
            foreach (var origin in biome.NaturalTiles.Keys)
                Evict(biome, origin);
            biome.NaturalTiles.Clear();
            _mapSystem.SetTiles(_ground, grid, _changes);
        }
        _ground = EntityUid.Invalid;
        _preview = default;
        _pending = null;
    }
}
