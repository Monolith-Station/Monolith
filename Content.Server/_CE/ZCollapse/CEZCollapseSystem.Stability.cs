/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Content.Shared.Maps;
using Robust.Shared.Map.Components;

namespace Content.Server._CE.ZCollapse;

public sealed partial class CEZCollapseSystem
{
    private static readonly TimeSpan StabilitySlice = TimeSpan.FromMilliseconds(2);
    private readonly Queue<EntityUid> _dirtyQueue = new();
    private readonly Dictionary<EntityUid, EntityUid?> _activeGrids = new();
    private IEnumerator<int>? _stabilityStage;
    private StabilityJob? _stabilitySnapshot;
    private Task<Dictionary<EntityUid, StabilityJob.GridResult>>? _stabilityWorker;
    private CancellationTokenSource? _stabilityCancellation;

    public override void Shutdown()
    {
        StopStabilityWork();
        base.Shutdown();
    }

    private void UpdateStability()
    {
        if (_activeGrids.Count == 0 && !TryBeginStabilitySnapshot())
            return;

        if (StabilityInputsChanged())
        {
            _stabilityCancellation?.Cancel();
            if (_stabilityWorker is { IsCompleted: false })
                return;

            foreach (var uid in _activeGrids.Keys)
                MarkDirty(uid);
            StopStabilityWork();
            return;
        }

        if (_stabilityWorker is { } worker)
        {
            if (!worker.IsCompleted)
                return;

            if (!worker.IsCompletedSuccessfully)
            {
                StopStabilityWork();
                return;
            }

            _stabilityWorker = null;
#pragma warning disable RA0004 // IsCompletedSuccessfully guarantees this read cannot block.
            _stabilityStage = ApplyStability(worker.Result).GetEnumerator();
#pragma warning restore RA0004
        }

        var started = Stopwatch.GetTimestamp();
        for (var steps = 0; steps < 4096 && Stopwatch.GetElapsedTime(started) < StabilitySlice; steps++)
        {
            if (_stabilityStage!.MoveNext())
                continue;

            _stabilityStage.Dispose();
            _stabilityStage = null;
            if (_stabilitySnapshot is { } snapshot)
            {
                _stabilitySnapshot = null;
                _stabilityCancellation = new CancellationTokenSource();
                _stabilityWorker = snapshot.Run(_stabilityCancellation.Token);
            }
            else
            {
                StopStabilityWork();
            }
            return;
        }
    }

    private bool TryBeginStabilitySnapshot()
    {
        for (var i = 0; i < 32 && _dirtyQueue.TryDequeue(out var gridUid); i++)
        {
            if (!_dirtyGrids.Remove(gridUid) || !_stabilityQuery.HasComponent(gridUid))
                continue;

            foreach (var uid in GetColumn(gridUid, _stabilityQuery.HasComponent))
            {
                _activeGrids.TryAdd(uid, Transform(uid).MapUid);
                _dirtyGrids.Remove(uid);
            }

            _stabilitySnapshot = new StabilityJob();
            _stabilityStage = CaptureStability(_stabilitySnapshot).GetEnumerator();
            return true;
        }

        return false;
    }

    private bool StabilityInputsChanged()
    {
        foreach (var (uid, map) in _activeGrids)
        {
            if (_dirtyGrids.Contains(uid) || !_stabilityQuery.HasComponent(uid) ||
                !_gridQuery.HasComponent(uid) || !_xformQuery.TryGetComponent(uid, out var xform) || xform.MapUid != map)
                return true;
        }
        return false;
    }

    private IEnumerable<int> CaptureStability(StabilityJob snapshot)
    {
        foreach (var (gridUid, map) in _activeGrids)
        {
            var comp = _stabilityQuery.Comp(gridUid);
            var grid = _gridQuery.Comp(gridUid);
            if (comp.SupportLowestLevel && IsLowestZLevel(gridUid))
                snapshot.SupportedBaseGrids.Add(gridUid);

            var implicitGround = HasImplicitGroundSupport(gridUid, comp);
            if (!implicitGround)
            {
                var tiles = _map.GetAllTilesEnumerator(gridUid, grid);
                while (tiles.MoveNext(out var tile))
                {
                    snapshot.LiveNodes.Add((gridUid, tile.Value.GridIndices));
                    yield return 0;
                }
            }

            foreach (var coreUid in comp.Cores)
            {
                if (_coreQuery.TryGetComponent(coreUid, out var core) && _xformQuery.TryGetComponent(coreUid, out var xform))
                    snapshot.CoreSeeds.Add((gridUid, _map.TileIndicesFor(gridUid, grid, xform.Coordinates), core.LevitationForce));
                yield return 0;
            }

            if (map is not { } mapUid || !_zMapQuery.TryGetComponent(mapUid, out var zMap) ||
                !_zLevel.TryMapUp((mapUid, zMap), out var aboveMap) ||
                !TryGetParticipatingGrid(aboveMap.Owner, out var aboveGrid) ||
                !_gridQuery.TryGetComponent(aboveGrid, out var aboveGridComp))
                continue;

            foreach (var supportUid in comp.Supports)
            {
                if (_supportQuery.TryGetComponent(supportUid, out var support) &&
                    _xformQuery.TryGetComponent(supportUid, out var xform) &&
                    TryGetTileOnGrid(aboveGrid, aboveGridComp, _transform.GetWorldPosition(xform), out var aboveTile))
                {
                    var tile = _map.TileIndicesFor(gridUid, grid, xform.Coordinates);
                    if (implicitGround && _map.TryGetTile(grid, tile, out var ground) && !ground.IsEmpty)
                        snapshot.LiveNodes.Add((gridUid, tile));
                    AddBridge(snapshot.Bridges, (gridUid, tile), (aboveGrid, aboveTile), support.SupportStrength, support.TransferLoss);
                }
                yield return 0;
            }
        }
    }

    private IEnumerable<int> ApplyStability(Dictionary<EntityUid, StabilityJob.GridResult> results)
    {
        var staged = new List<(EntityUid Grid, CEGridStabilityComponent Component,
            Dictionary<Vector2i, int> Stability, Dictionary<Vector2i, TimeSpan> Pending)>();
        foreach (var (uid, map) in _activeGrids)
        {
            var comp = _stabilityQuery.Comp(uid);
            var grid = _gridQuery.Comp(uid);
            var result = results.GetValueOrDefault(uid) ?? new StabilityJob.GridResult();
            var pending = new Dictionary<Vector2i, TimeSpan>();
            if (_map.IsInitialized(map))
            {
                foreach (var tile in result.Unsupported)
                {
                    if (_map.TryGetTile(grid, tile, out var currentTile) && !currentTile.IsEmpty &&
                        _tileDefMan[currentTile.TypeId] is not ContentTileDefinition { Indestructible: true })
                    {
                        if (!comp.PendingCollapses.TryGetValue(tile, out var deadline))
                        {
                            var coords = _map.GridTileToLocal(uid, grid, tile);
                            SpawnAtPosition(CollapseDustEffect, coords);
                            _audio.PlayPvs(CollapseSound, coords);
                            deadline = _timing.CurTime + TimeSpan.FromSeconds(
                                _random.NextFloat(CollapseDelayMinSeconds, CollapseDelayMaxSeconds));
                        }
                        pending.Add(tile, deadline);
                    }
                    yield return 0;
                }
            }
            staged.Add((uid, comp, result.Stability, pending));
        }

        // Publish the whole column together so collapse never runs against a partial result.
        if (StabilityInputsChanged())
        {
            foreach (var uid in _activeGrids.Keys)
                MarkDirty(uid);
            yield break;
        }

        foreach (var (uid, comp, stability, pending) in staged)
        {
            comp.Stability = stability;
            comp.PendingCollapses = pending;
            _debugDirtyGrids.Add(uid);
        }
    }

    private void StopStabilityWork()
    {
        _stabilityStage?.Dispose();
        _stabilityStage = null;
        _stabilitySnapshot = null;
        _stabilityCancellation?.Cancel();
        _stabilityCancellation?.Dispose();
        _stabilityCancellation = null;
        if (_stabilityWorker is { } worker)
        {
            if (worker.IsFaulted)
                Log.Error($"ZCollapse: stability job faulted: {worker.Exception}");
            else if (!worker.IsCompleted)
                _ = worker.ContinueWith(static task => { _ = task.Exception; },
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        _stabilityWorker = null;
        _activeGrids.Clear();
    }
}
