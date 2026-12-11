using Robust.Shared.Map.Components;

namespace Content.Server._CE.ZCollapse;

public sealed partial class CEZCollapseSystem
{
    public bool? CanSupportTile(EntityUid grid, Vector2i cell) =>
        GetConstructionSeeds(grid, [cell])?.ContainsKey(cell);

    public Dictionary<Vector2i, int>? GetConstructionSeeds(EntityUid grid, HashSet<Vector2i> cells)
    {
        if (!_stabilityQuery.TryGetComponent(grid, out var stability) ||
            !_gridQuery.TryGetComponent(grid, out var gridComp) ||
            stability.SupportLowestLevel && IsLowestZLevel(grid))
        {
            var full = new Dictionary<Vector2i, int>(cells.Count);
            foreach (var cell in cells)
                full.Add(cell, LowestLevelSupportValue);
            return full;
        }

        if (IsPending(grid))
            return null;

        EntityUid? below = null;
        if (TryGetOwningMap(grid, out var map) &&
            _zLevel.TryMapDown(map, out var lowerMap) &&
            TryGetParticipatingGrid(lowerMap.Owner, out var lower))
        {
            if (IsPending(lower))
                return null;
            below = lower;
        }

        var strengths = new Dictionary<Vector2i, int>();
        foreach (var cell in cells)
        {
            var strength = stability.Stability.GetValueOrDefault(cell);
            foreach (var offset in CEStabilityFloodFill.CardinalOffsets)
                strength = Math.Max(strength, stability.Stability.GetValueOrDefault(cell + offset) - 1);

            AddSupport(cell, strength);
        }

        if (below is { } belowGrid && TryGetParticipatingGrid(map, out var receivingGrid) && receivingGrid == grid &&
            _stabilityQuery.TryGetComponent(belowGrid, out var belowStability) &&
            _gridQuery.TryGetComponent(belowGrid, out var belowGridComp))
        {
            foreach (var uid in belowStability.Supports)
            {
                if (!_supportQuery.TryGetComponent(uid, out var support) ||
                    !_xformQuery.TryGetComponent(uid, out var xform) || !xform.Anchored || xform.GridUid != belowGrid ||
                    !TryGetTileOnGrid(grid, gridComp, _transform.GetWorldPosition(xform), out var aboveCell) ||
                    !cells.Contains(aboveCell))
                    continue;

                var supportCell = _map.TileIndicesFor(belowGrid, belowGridComp, xform.Coordinates);
                var belowStrength = belowStability.Stability.GetValueOrDefault(supportCell);
                if (HasImplicitGroundSupport(belowGrid, belowStability) &&
                    _map.TryGetTile(belowGridComp, supportCell, out var ground) && !ground.IsEmpty)
                    belowStrength = Math.Max(belowStrength, LowestLevelSupportValue);

                AddSupport(aboveCell, Math.Min(support.SupportStrength, belowStrength - support.TransferLoss));
            }
        }

        return strengths;

        void AddSupport(Vector2i cell, int strength)
        {
            if (strength > strengths.GetValueOrDefault(cell))
                strengths[cell] = strength;
        }
    }

    private bool IsPending(EntityUid grid) =>
        _dirtyGrids.Contains(grid) || _activeGrids.ContainsKey(grid) || _pendingIndexScan.Contains(grid);
}
