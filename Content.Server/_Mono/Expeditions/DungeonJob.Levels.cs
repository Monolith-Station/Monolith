using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Server.Light.EntitySystems;
using Content.Server.Parallax;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Light.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    private async Task<bool> GenerateLevels(WarehousePlan.Storeys decks, WarehouseDunGen style,
        SharedDistrictDunGen shared, Random lootRandom)
    {
        var random = new Random(_seed);
        var caves = new Random(_seed);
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
                var variant = depth < 0 && floor == decks.Settings.CaveFloor ? caves : random;
                batch.Add((tile, _tile.GetVariantTile(_prototype.Index(floor), variant)));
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
            if (depth < 0)
            {
                await _entManager.System<BiomeSystem>().FillBedrock(map, grid, _prototype.Index(decks.Settings.Bedrock),
                    _seed, deck.Floors.Keys, SuspendDungeon);
                if (!ValidateResume() || grid.Deleted)
                    return false;

                foreach (var tile in deck.Grime)
                {
                    var coords = _maps.GridTileToLocal(map, grid, tile).Offset(-grid.TileSizeHalfVector);
                    _decals.TryAddDecal(style.Grime[caves.Next(style.Grime.Count)], coords, out _,
                        rotation: Angle.FromDegrees(caves.Next(4) * 90), cleanable: true);
                    await SuspendDungeon();
                    if (!ValidateResume() || grid.Deleted)
                        return false;
                }

                foreach (var (tile, floor) in deck.Floors)
                {
                    if (floor != decks.Settings.CaveFloor || caves.NextSingle() >= style.PebbleChance)
                        continue;
                    var coords = _maps.GridTileToLocal(map, grid, tile).Offset(-grid.TileSizeHalfVector);
                    _decals.TryAddDecal(style.Stones[caves.Next(style.Stones.Count)], coords, out _);
                    await SuspendDungeon();
                    if (!ValidateResume() || grid.Deleted)
                        return false;
                }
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
                var coords = _maps.GridTileToLocal(map, grid, tile);
                var entity = _entManager.SpawnAttachedTo(prototype, coords, rotation: angle);
                if (shared.Stock.TryGetValue(prototype, out var table))
                    StockDistrictFixture(table, lootRandom, entity, coords);
                await SuspendDungeon();
                if (!ValidateResume() || grid.Deleted)
                    return false;
            }
        }
        return true;
    }
}
