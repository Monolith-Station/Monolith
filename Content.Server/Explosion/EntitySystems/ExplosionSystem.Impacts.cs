using System.Numerics;
using Content.Shared.CCVar;
using Content.Shared.Explosion;
using Content.Shared.Explosion.Components;
using Robust.Server.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server.Explosion.EntitySystems;

public sealed partial class ExplosionSystem
{
    private readonly Queue<ImpactBatch> _impacts = new();

    internal void QueueGridImpacts(Entity<MapGridComponent> grid, HashSet<Vector2i> tiles,
        ProtoId<ExplosionPrototype> type, float intensity, float slope, float peak)
    {
        if (tiles.Count == 0)
            return;

        var blast = new QueuedExplosion
        {
            Proto = _prototypeManager.Index(type),
            TotalIntensity = intensity,
            Slope = slope,
            MaxTileIntensity = peak,
            Cause = grid.Owner,
            TileBreakScale = 1f,
            MaxTileBreak = int.MaxValue,
            CanCreateVacuum = true,
        };
        var origins = new Vector2i[tiles.Count];
        tiles.CopyTo(origins);
        _robustRandom.Shuffle(origins.AsSpan()); // so it looks a bit more sequenced
        _impacts.Enqueue(new ImpactBatch(grid, origins, blast));
    }

    internal sealed class ImpactBatch(Entity<MapGridComponent> grid, Vector2i[] tiles, QueuedExplosion blast)
    {
        public readonly Entity<MapGridComponent> Grid = grid;
        public readonly QueuedExplosion Blast = blast;
        public readonly Vector2i[] Origins = tiles;
        public int Remaining = tiles.Length;
        public Explosion? Active;
        public bool CheckSplits;
        public readonly Dictionary<Entity<MapGridComponent>, Dictionary<Vector2i, Tile>> Changes = new();
        public Entity<ExplosionVisualsComponent>? Visual;
        public readonly Dictionary<(EntityUid Grid, Vector2i Tile), int> Rings = new();

        public void AddTiles(Entity<MapGridComponent> target, List<(Vector2i, Tile)> changes)
        {
            var pending = Changes.GetOrNew(target);
            foreach (var (tile, value) in changes)
                pending[tile] = value;
        }
    }

    private void ProcessImpacts(double budget)
    {
        var remaining = _cfg.GetCVar(CCVars.ExplosionImpactTilesPerTick);
        var batches = _impacts.Count;
        while (batches-- > 0 && remaining > 0 && Stopwatch.Elapsed.TotalMilliseconds < budget)
        {
            var batch = _impacts.Peek();
            var grid = batch.Grid;
            if (!grid.Comp.Running || TerminatingOrDeleted(grid.Owner))
            {
                _impacts.Dequeue();
                continue;
            }

            try
            {
                var now = Stopwatch.Elapsed.TotalMilliseconds;
                var slice = (budget - now) / (batches + 1);
                var spawnDeadline = now + Math.Max(slice - 0.25, slice / 2);
                var tileQuota = remaining - Math.Max(1, remaining / (batches + 1));
                // Every origin runs the normal flood and damage pass, including all overlapping neighbours.
                while (remaining > tileQuota && batch.Remaining > 0 && Stopwatch.Elapsed.TotalMilliseconds < spawnDeadline)
                {
                    if (batch.Active == null)
                    {
                        var origin = batch.Origins[batch.Remaining - 1];
                        batch.Blast.Epicenter = _map.GridTileToLocal(grid.Owner, grid.Comp, origin);
                        batch.Active = SpawnExplosion(batch.Blast, batch);
                    }

                    if (batch.Active != null)
                    {
                        remaining -= batch.Active.Process(remaining, budget, batch);
                        if (!batch.Active.FinishedProcessing)
                            break;
                        batch.Active = null;
                    }
                    batch.Remaining--;
                }
            }
            catch
            {
                batch.Active = null;
                batch.Remaining--;
                throw;
            }
            finally
            {
                FinishImpactVisual(batch);
                CommitImpactTiles(batch);
                // Finish the active flood before another hull can resolve the same world position.
                if (batch.Active == null)
                {
                    _impacts.Dequeue();
                    if (batch.Remaining > 0)
                        _impacts.Enqueue(batch);
                }
            }

            if (batch.Active != null)
                break;
        }
    }

    private void CommitImpactTiles(ImpactBatch batch)
    {
        foreach (var (grid, changes) in batch.Changes)
        {
            if (!grid.Comp.Running || changes.Count == 0)
                continue;

            // Keep the source grid alive until the final queued origin has run.
            if (grid.Owner == batch.Grid.Owner && batch.Remaining > 0 && changes.Count >= _map.GetFilledTileCount(grid))
                continue;

            var tiles = new List<(Vector2i, Tile)>(changes.Count);
            foreach (var (index, tile) in changes)
                tiles.Add((index, tile));
            changes.Clear();

            // Splits change the local indices of pending origins. Defer only our own split checks.
            var defer = grid.Owner == batch.Grid.Owner && grid.Comp.CanSplit;
            if (defer)
                grid.Comp.CanSplit = false;
            try
            {
                _map.SetTiles(grid, tiles);
            }
            finally
            {
                if (defer)
                {
                    grid.Comp.CanSplit = true;
                    batch.CheckSplits = true;
                }
            }
        }

        if (batch.Remaining == 0 && batch.CheckSplits && batch.Grid.Comp.Running)
            EntityManager.System<GridFixtureSystem>().CheckSplits(batch.Grid.Owner);
    }

    private void AddImpactVisual(ImpactBatch batch, MapCoordinates pos, Matrix3x2 matrix, ExplosionSpaceTileFlood? space,
        IEnumerable<ExplosionGridTileFlood> grids, List<float> intensity)
    {
        if (batch.Visual is { } previous && (previous.Comp.SpaceMatrix != matrix ||
            previous.Comp.Epicenter.MapId != pos.MapId || space != null && previous.Comp.SpaceTileSize != space.TileSize))
            FinishImpactVisual(batch);

        var visual = batch.Visual ??= CreateVisual(pos, batch.Blast.Proto.ID, matrix, space?.TileSize ?? DefaultTileSize);
        var levels = visual.Comp.Intensity;
        for (var i = 0; i < intensity.Count; i++)
        {
            if (i == levels.Count)
                levels.Add(intensity[i]);
            else
                levels[i] = Math.Max(levels[i], intensity[i]);
        }

        foreach (var grid in grids)
            AddRings(grid.Grid.Owner, grid.TileLists);
        if (space != null)
            AddRings(EntityUid.Invalid, space.TileLists);

        void AddRings(EntityUid uid, Dictionary<int, List<Vector2i>> rings)
        {
            foreach (var (ring, indices) in rings)
            foreach (var tile in indices)
            {
                var key = (uid, tile);
                if (!batch.Rings.TryGetValue(key, out var prev) || ring < prev)
                    batch.Rings[key] = ring;
            }
        }
    }

    private void FinishImpactVisual(ImpactBatch batch)
    {
        if (batch.Visual is not { } visual)
            return;

        foreach (var ((grid, tile), ring) in batch.Rings)
        {
            var tiles = grid.IsValid() ? visual.Comp.Tiles.GetOrNew(grid) : visual.Comp.SpaceTiles ??= new();
            tiles.GetOrNew(ring).Add(tile);
        }
        FinishVisual(visual.Owner);
        batch.Rings.Clear();
        batch.Visual = null;
    }
}
