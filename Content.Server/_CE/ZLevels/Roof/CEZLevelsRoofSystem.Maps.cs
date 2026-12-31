/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Linq;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Roof; // Mono
using Content.Shared._Mono.Expeditions; // Mono
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems; // Mono
using Content.Shared.Maps;
using Robust.Shared.Map; // Mono

namespace Content.Server._CE.ZLevels.Roof;

public sealed partial class CEZLevelsRoofSystem
{
    private List<(Vector2i Index, bool Shadow, bool Weather)> _covers = new(); // Mono

    private void InitMaps()
    {
        SubscribeLocalEvent<CEZMapNetworkComponent, CEZLevelMapNetworkUpdatedEvent>(OnMapNetworkUpdated);
        // Mono Start - eris-webserv/Monolith pzn_planet_redo
        SubscribeLocalEvent<CEZMapComponent, ComponentShutdown>(OnMapRemoved);
        SubscribeLocalEvent<RoofComponent, TileChangedEvent>(OnMapTileChanged);
        SubscribeLocalEvent<CEZMapComponent, RoofChangedEvent>(OnRoofChanged);
        // Mono End
    }

    private void OnMapNetworkUpdated(Entity<CEZMapNetworkComponent> ent, ref CEZLevelMapNetworkUpdatedEvent args)
    {
        RecalculateMapRoofs(ent);
    }

    // Mono Start - eris-webserv/Monolith pzn_planet_redo
    private void OnMapRemoved(Entity<CEZMapComponent> ent, ref ComponentShutdown args)
    {
        if (TerminatingOrDeleted(ent) || !RoofQuery.TryComp(ent, out var roof))
            return;

        roof.ZLevelData = null;
        roof.ZLevelWeatherData = null;
        Dirty(ent.Owner, roof);
    }

    private (bool Shadow, bool Weather) GetCover(Tile tile)
    {
        if (tile.IsEmpty)
            return default;

        var def = (ContentTileDefinition) TilDefMan[tile.TypeId];
        return (!def.Transparent, def.Transparent && !def.MapAtmosphere);
    }

    private static bool SetCover(Dictionary<Vector2i, ulong> data, Vector2i index, bool covered)
    {
        var chunk = SharedMapSystem.GetChunkIndices(index, RoofComponent.ChunkSize);
        var old = data.GetValueOrDefault(chunk);
        var bit = SharedRoofSystem.GetRoofBit(index);
        var next = covered ? old | bit : old & ~bit;
        if (old == next)
            return false;

        if (next == 0)
            data.Remove(chunk);
        else
            data[chunk] = next;
        return true;
    }

    private void RecalculateMapRoofs(Entity<CEZMapNetworkComponent> network)
    {
        var bakedRoofs = network.Comp.Components.Values.Any(entry => entry.Component is CEZLevelRoofComponent { BakedRoofs: true });
        var shadows = new Dictionary<Vector2i, ulong>();
        var weather = new Dictionary<Vector2i, ulong>();
        foreach (var (depth, uid) in network.Comp.ZLevels.OrderByDescending(kv => kv.Key)) // depth sorting
        {
            if (uid is not { } map || !GridQuery.TryComp(map, out var grid))
                continue;

            var roof = EnsureComp<RoofComponent>(map);
            if (bakedRoofs && roof.ZLevelData == null)
                roof.Data.Clear();

            roof.ZLevelData = new(shadows);
            roof.ZLevelWeatherData = new(weather);
            Dirty(map, roof);

            if (depth == network.Comp.SortedMin || HasComp<DistrictSurfaceComponent>(map)) // Mono
                break;

            foreach (var (chunk, mask) in roof.Data)
                shadows[chunk] = shadows.GetValueOrDefault(chunk) | mask;

            foreach (var tile in Map.GetAllTiles(map, grid))
            {
                var cover = GetCover(tile.Tile);
                if (cover.Shadow)
                    SetCover(shadows, tile.GridIndices, true);
                if (cover.Weather)
                    SetCover(weather, tile.GridIndices, true);
            }
        }
    }

    private void OnRoofChanged(Entity<CEZMapComponent> ent, ref RoofChangedEvent args)
    {
        if (!RoofQuery.TryComp(ent, out var roof) || !GridQuery.TryComp(ent, out var grid))
            return;

        _covers.Clear();
        AddColumn(roof, args.Index, GetCover(Map.GetTileRef(ent.Owner, grid, args.Index).Tile));
        PropagateCover(ent);
    }

    private void OnMapTileChanged(Entity<RoofComponent> ent, ref TileChangedEvent args)
    {
        var roof = ent.Comp;
        if (roof.ZLevelData == null || !ZMapQuery.TryComp(ent, out var map) || HasComp<DistrictSurfaceComponent>(ent)) // Mono
            return;

        _covers.Clear();
        foreach (var change in args.Changes)
        {
            var cover = GetCover(change.NewTile);
            if (cover != GetCover(change.OldTile))
                AddColumn(roof, change.GridIndices, cover);
        }

        if (_covers.Count > 0)
            PropagateCover((ent.Owner, map));
    }

    private void AddColumn(RoofComponent roof, Vector2i index, (bool Shadow, bool Weather) cover)
    {
        var (shadow, weather) = cover;
        var chunk = SharedMapSystem.GetChunkIndices(index, RoofComponent.ChunkSize);
        shadow |= SharedRoofSystem.HasRoofFlag(roof, index);
        weather |= roof.ZLevelWeatherData != null &&
                   (roof.ZLevelWeatherData.GetValueOrDefault(chunk) & SharedRoofSystem.GetRoofBit(index)) != 0;
        _covers.Add((index, shadow, weather));
    }

    /// <summary>
    /// Mono - Planetary map path: propagate roof state down through the z-map network.
    /// </summary>
    private void PropagateCover(Entity<CEZMapComponent> ent)
    {
        foreach (var map in ZLevel.GetAllMapsBelow(ent))
        {
            if (!GridQuery.TryComp(map, out var grid) || !RoofQuery.TryComp(map, out var roof) ||
                roof.ZLevelData == null || roof.ZLevelWeatherData == null)
                continue;

            var changed = false;
            for (var i = 0; i < _covers.Count; i++)
            {
                var (index, shadow, weather) = _covers[i];
                changed |= SetCover(roof.ZLevelData, index, shadow);
                changed |= SetCover(roof.ZLevelWeatherData, index, weather);

                if (Map.TryGetTile(grid, index, out var tile))
                {
                    var cover = GetCover(tile);
                    shadow |= cover.Shadow;
                    weather |= cover.Weather;
                }

                _covers[i] = (index, shadow || SharedRoofSystem.HasRoofFlag(roof, index), weather);
            }

            if (!changed)
                break;

            Dirty(map, roof);
        }
    }
    // Mono End
}
