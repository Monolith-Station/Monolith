namespace Content.Server.NPC.Pathfinding;

public sealed partial class PathfindingSystem
{
    internal bool ClearDistrictPaths(EntityUid map)
    {
        if (!TryComp<GridPathfindingComponent>(map, out var grid))
            return true;

        if (grid.RetiringChunks == null)
        {
            if (!MetaData(map).EntityPaused || grid.PortalLookup.Count != 0)
                return true;

            grid.RetiringChunks = new Queue<Vector2i>(grid.Chunks.Keys);
            grid.DirtyChunks.Clear();
            grid.RebuildOrder.Clear();
        }

        for (var i = 0; i < ChunkBatchSize && grid.RetiringChunks.TryDequeue(out var origin); i++)
        {
            if (!grid.Chunks.Remove(origin, out var chunk))
                continue;

            foreach (var tile in chunk.Polygons)
                ClearTilePolys(tile);
        }

        return grid.RetiringChunks.Count == 0;
    }
}
