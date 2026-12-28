using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Server.Light.EntitySystems;
using Content.Shared.Light.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    private async Task<bool> GenerateLevels(WarehousePlan.Storeys decks)
    {
        var random = new Random(_seed);
        var levels = _entManager.System<DistrictStackSystem>();
        var roofs = _entManager.System<RoofSystem>();
        var stack = levels.Create(_gridUid, decks.Settings);
        WarehousePlan.Deck Floor(int depth) => depth switch
        {
            -1 => decks.Basement,
            0 => decks.Street,
            _ => decks.Upper[depth - 1],
        };

        var batch = new List<(Vector2i, Tile)>(128);
        foreach (var (map, depth) in stack.Maps)
        {
            if (depth == 0 || depth == stack.Climate.CloudLevel)
                continue;
            var deck = Floor(depth);
            var grid = _entManager.GetComponent<MapGridComponent>(map);
            foreach (var (tile, floor) in deck.Floors)
            {
                batch.Add((tile, _tile.GetVariantTile(_prototype.Index(floor), random)));
                if (batch.Count < 128)
                    continue;
                _maps.SetTiles(map, grid, batch);
                batch.Clear();
                await SuspendDungeon();
                if (!ValidateResume() || grid.Deleted)
                    return false;
            }
            if (batch.Count > 0)
            {
                _maps.SetTiles(map, grid, batch);
                batch.Clear();
            }
            var roof = _entManager.GetComponent<RoofComponent>(map);
            foreach (var tile in deck.Cover)
                roofs.SetRoof((map, grid, roof), tile, true);
        }
        foreach (var stair in decks.Chart.Stairs)
        {
            if (stair.From == -1)
                _maps.SetTile(_gridUid, _grid, stair.Tile, Tile.Empty);
        }
        levels.Link(_gridUid, stack, decks.Chart);
        await SuspendDungeon();
        if (!ValidateResume())
            return false;

        foreach (var (map, depth) in stack.Maps)
        {
            if (depth == stack.Climate.CloudLevel)
                continue;
            var grid = _entManager.GetComponent<MapGridComponent>(map);
            foreach (var (tile, prototype, angle) in Floor(depth).Objects)
            {
                _entManager.SpawnAttachedTo(prototype, _maps.GridTileToLocal(map, grid, tile), rotation: angle);
                await SuspendDungeon();
                if (!ValidateResume() || grid.Deleted)
                    return false;
            }
        }
        return true;
    }
}
