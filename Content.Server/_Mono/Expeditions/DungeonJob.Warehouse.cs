using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;
using Robust.Shared.Map;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    private async Task<Dungeon> GenerateWarehouse(Vector2i position, WarehouseDunGen style, HashSet<Vector2i> reserved, Random random)
    {
        if (style.Crates.Count == 0)
        {
            LogDataError(typeof(WarehouseDunGen));
            return Dungeon.Empty;
        }

        var plan = new WarehousePlan(position, style, random);
        plan.Generate();
        if (reserved.Overlaps(plan.Floors.Keys))
            return Dungeon.Empty;

        var batch = new List<(Vector2i, Tile)>(128);
        foreach (var (tile, floor) in plan.Floors)
        {
            batch.Add((tile, _tile.GetVariantTile(_prototype.Index(floor), random)));
            if (batch.Count < 128)
                continue;

            _maps.SetTiles(_gridUid, _grid, batch);
            batch.Clear();
            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        if (batch.Count > 0)
            _maps.SetTiles(_gridUid, _grid, batch);

        foreach (var (tile, fixture) in plan.Fixtures)
        {
            _entManager.SpawnAtPosition(fixture, _maps.GridTileToLocal(_gridUid, _grid, tile));
            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        foreach (var (tile, item) in plan.Contents)
        {
            _entManager.SpawnAtPosition(item, _maps.GridTileToLocal(_gridUid, _grid, tile));
            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        return plan.Dungeon;
    }
}
