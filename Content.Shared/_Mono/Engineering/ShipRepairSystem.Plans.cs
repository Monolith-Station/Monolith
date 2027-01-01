using Content.Shared._Mono.Engineering;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.ShipRepair;

public abstract partial class SharedShipRepairSystem
{
    public bool ResolvePlanTile(EntityCoordinates click, out EntityUid gridId, out Vector2i tile)
    {
        gridId = default;
        tile = default;
        if (!TryResolveGrid(click, out var grid, out var local))
            return false;
        gridId = grid.Owner;
        tile = _map.LocalToTile(grid, grid.Comp, local);
        return true;
    }

    public int EstimateRepair(Entity<ShipRepairToolComponent> tool, EntityUid gridId, Vector2i tile, out uint revision) =>
        EstimateRepair(tool, gridId, tile, out revision, out _, out _, null);

    public int EstimateRepair(Entity<ShipRepairToolComponent> tool, EntityUid gridId, Vector2i tile, out uint revision,
        out bool pending, out int? floor, List<EntProtoId>? objects)
    {
        pending = false;
        floor = null;
        revision = 0;
        if (!TryComp<ShipRepairDataComponent>(gridId, out var data) || !TryComp<MapGridComponent>(gridId, out var map) ||
            !CanRepairGrid(gridId, tool))
            return -1;
        revision = data.Revision;
        if (!TryGetChunk(data, tile, out var chunk))
            return 0;
        var plan = new ShipRepairDoAfterEvent
        {
            TargetGridIndices = tile,
            LocalClick = _map.GridTileToLocal(gridId, map, tile).Position,
            CurrentTile = _map.GetTileRef(gridId, map, tile).Tile.TypeId,
            StoredTile = GetStoredTile(chunk, tile, data.ChunkSize),
        };
        if (NeedsTile(tool.Comp, plan))
            floor = plan.StoredTile;
        pending = floor != null;
        var cost = pending ? tool.Comp.TileRepairCost : 0;
        if (!tool.Comp.EnableEntityRepair)
            return cost;
        var exists = false;
        foreach (var spec in chunk.Entities.Values)
        {
            if (TryGetCandidate(tool, (gridId, map), data, chunk, plan, spec, ref exists, out var repairable, out _))
            {
                pending = true;
                cost += repairable.RepairCost;
                objects?.Add(data.EntityPalette[spec.ProtoIndex]);
            }
        }
        return cost;
    }

    public bool CanReachPlanTile(EntityUid user, Entity<MapGridComponent> grid, Vector2i tile) =>
        CanReachRepairTarget(user, grid, tile, _map.GridTileToLocal(grid, grid.Comp, tile).Position);
}
