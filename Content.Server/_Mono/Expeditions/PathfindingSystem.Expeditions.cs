using Content.Shared.Tag;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.NPC.Pathfinding;

[RegisterComponent]
public sealed partial class ExpeditionHazardComponent : Component
{
    [DataField]
    public ProtoId<TagPrototype>? Bridge;
}

public sealed partial class PathfindingSystem
{
    [Dependency] private TagSystem _tags = default!;

    internal bool HazardousTile(EntityUid grid, MapGridComponent floor, Vector2i tile)
    {
        if (Count<ExpeditionHazardComponent>() == 0)
            return false;

        foreach (var uid in _maps.GetAnchoredEntities(grid, floor, tile))
        {
            if (!TryComp<ExpeditionHazardComponent>(uid, out var hazard))
                continue;
            if (hazard.Bridge is not { } bridge)
                return true;

            var covered = false;
            foreach (var cover in _maps.GetAnchoredEntities(grid, floor, tile))
            {
                if (!_tags.HasTag(cover, bridge))
                    continue;
                covered = true;
                break;
            }
            if (!covered)
                return true;
        }
        return false;
    }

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
