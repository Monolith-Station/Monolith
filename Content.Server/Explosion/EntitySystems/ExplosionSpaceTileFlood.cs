using Content.Shared.Atmos;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using static Content.Server.Explosion.EntitySystems.ExplosionSystem;

namespace Content.Server.Explosion.EntitySystems;

/// <summary>
///     See <see cref="ExplosionTileFlood"/>.
/// </summary>
public sealed class ExplosionSpaceTileFlood : ExplosionTileFlood
{
    /// <summary>
    ///     The keys of this dictionary correspond to space tiles that intersect a grid. The values have information
    ///     about what grid (which could be more than one), and in what directions the space-based explosion is allowed
    ///     to propagate from this tile.
    /// </summary>
    private readonly Dictionary<Vector2i, BlockedSpaceTile> _gridBlockMap;
    private readonly Dictionary<Vector2i, NeighborFlag>? _referenceEdges;
    private readonly EntityUid? _referenceGrid;

    /// <summary>
    ///     After every iteration, this data set will store all the grid-tiles that were reached as a result of the
    ///     explosion expanding in space.
    /// </summary>
    public Dictionary<EntityUid, HashSet<Vector2i>> GridJump = new();

    public ushort TileSize = ExplosionSystem.DefaultTileSize;

    public ExplosionSpaceTileFlood(ExplosionSystem system, MapCoordinates epicentre, EntityUid? referenceGrid, List<EntityUid> localGrids, float maxDistance)
    {
        _referenceGrid = referenceGrid;
        (_gridBlockMap, TileSize, _referenceEdges) = system.TransformGridEdges(epicentre, referenceGrid, localGrids, maxDistance);
        system.GetUnblockedDirections(_gridBlockMap, TileSize);
    }

    public int AddNewTiles(int iteration, HashSet<Vector2i> inputSpaceTiles)
    {
        NewTiles = new();
        NewBlockedTiles = new();
        NewFreedTiles = new();
        GridJump = new();

        // Adjacent tiles
        if (TileLists.TryGetValue(iteration - 2, out var adjacent))
            AddNewAdjacentTiles(iteration, adjacent);
        if (FreedTileLists.TryGetValue((iteration - 2) % 3, out var delayedAdjacent))
            AddNewAdjacentTiles(iteration, delayedAdjacent);

        // Diagonal tiles
        if (TileLists.TryGetValue(iteration - 3, out var diagonal))
            AddNewDiagonalTiles(iteration, diagonal);
        if (FreedTileLists.TryGetValue((iteration - 3) % 3, out var delayedDiagonal))
            AddNewDiagonalTiles(iteration, delayedDiagonal);

        // Tiles entering space from some grid.
        foreach (var tile in inputSpaceTiles)
        {
            ProcessNewTile(iteration, tile, AtmosDirection.All);
        }

        // Store new tiles
        if (NewTiles.Count != 0)
            TileLists[iteration] = NewTiles;
        if (NewBlockedTiles.Count != 0)
            BlockedTileLists[iteration] = NewBlockedTiles;
        FreedTileLists[iteration % 3] = NewFreedTiles;

        // return new tile count
        return NewTiles.Count + NewBlockedTiles.Count;
    }

    private void JumpToGrid(Vector2i tile)
    {
        if (_referenceGrid is { } grid && _referenceEdges?.TryGetValue(tile, out var flags) == true)
        {
            // Diagonal-only edges block space but don't let the wave enter the grid.
            if ((flags & NeighborFlag.Cardinal) != 0)
                GridJump.GetOrNew(grid).Add(tile);
            return;
        }

        if (!_gridBlockMap.TryGetValue(tile, out var blocker))
            return;

        foreach (var edge in blocker.BlockingGridEdges)
        {
            if (edge.Grid is { } other)
                GridJump.GetOrNew(other).Add(edge.Tile);
        }
    }

    private void AddNewAdjacentTiles(int iteration, IEnumerable<Vector2i> tiles)
    {
        foreach (var tile in tiles)
        {
            var unblockedDirections = GetUnblockedDirectionOrAll(tile);

            if (unblockedDirections == AtmosDirection.Invalid)
                continue;

            for (var i = 0; i < Atmospherics.Directions; i++)
            {
                var direction = (AtmosDirection) (1 << i);

                if (!unblockedDirections.IsFlagSet(direction))
                    continue; // explosion cannot propagate in this direction. Ever.

                ProcessNewTile(iteration, tile.Offset(direction), i.ToOppositeDir());
            }
        }
    }

    public override void InitTile(Vector2i initialTile)
    {
        ProcessedTiles.Add(initialTile);
        TileLists[0] = new() { initialTile };

        // It might be the case that the initial space-explosion tile actually overlaps on a grid. In that case we
        // need to manually add it to the `spaceToGridTiles` dictionary. This would normally be done automatically
        // during the neighbor finding steps.
        JumpToGrid(initialTile);
    }

    protected override void ProcessNewTile(int iteration, Vector2i tile, AtmosDirection entryDirection)
    {
        if (!TryGetDirections(tile, out var directions))
        {
            // this tile does not intersect any grids. Add it (if its new) and continue.
            if (ProcessedTiles.Add(tile))
                NewTiles.Add(tile);
            return;
        }

        // Is the entry to this tile blocked?
        if ((directions & entryDirection) == 0)
        {
            // was this tile already entered from some other direction?
            if (EnteredBlockedTiles.Contains(tile))
                return;

            // Did the explosion already attempt to enter this tile from some other direction? 
            if (!UnenteredBlockedTiles.Add(tile))
                return;

            // First time the explosion is reaching this tile.
            NewBlockedTiles.Add(tile);
            JumpToGrid(tile);
        }

        // Was this tile already entered?
        if (!EnteredBlockedTiles.Add(tile))
            return;

        // Did the explosion already attempt to enter this tile from some other direction? 
        if (UnenteredBlockedTiles.Contains(tile))
        {
            NewFreedTiles.Add(tile);
            return;
        }

        // This is a completely new tile, and we just so happened to enter it from an unblocked direction.
        NewTiles.Add(tile);
        JumpToGrid(tile);
    }

    protected override AtmosDirection GetUnblockedDirectionOrAll(Vector2i tile)
    {
        TryGetDirections(tile, out var directions);
        return directions;
    }

    private bool TryGetDirections(Vector2i tile, out AtmosDirection directions)
    {
        if (_referenceEdges?.ContainsKey(tile) == true)
        {
            directions = AtmosDirection.Invalid;
            return true;
        }

        var blocked = _gridBlockMap.TryGetValue(tile, out var blocker);
        directions = blocker?.UnblockedDirections ?? AtmosDirection.All;
        return blocked;
    }
}
