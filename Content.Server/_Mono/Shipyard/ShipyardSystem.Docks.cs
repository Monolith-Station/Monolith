using System.Numerics;
using Content.Server._Mono.Drone.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private DronePointSystem _dronePoints = default!;

    private sealed record CachedDockOutline(GameTick TileTick, ShipyardDockOutline Outline);
    private System.Runtime.CompilerServices.ConditionalWeakTable<MapGridComponent, CachedDockOutline> _dockOutlines = new();

    private bool IsPurchaseDock(EntityUid console, EntityUid station, Entity<DockingComponent> dock,
        out TransformComponent xform)
    {
        xform = default!;
        if ((dock.Comp.DockType & DockType.Airlock) == DockType.None || TerminatingOrDeleted(dock) ||
            !TryComp<TransformComponent>(dock, out var port) || !port.Anchored ||
            port.GridUid is not { } grid || !HasComp<MapGridComponent>(grid) ||
            _station.GetOwningStation(grid) != station ||
            !IsLaunchGrid(grid) || port.MapUid != Transform(console).MapUid)
            return false;

        xform = port;
        return true;
    }

    private void OnDockPickerRequest(EntityUid uid, ShipyardConsoleComponent component, ShipyardDockPickerRequest args)
    {
        if (args.UiKey is not ShipyardConsoleUiKey key || args.Actor is not { Valid: true } player ||
            !_ui.IsUiOpen(uid, key, player))
            return;

        var grids = _enabled && component.Initialized ? GetDockPickerGrids(uid) : [];
        _ui.ServerSendUiMessage(uid, key, new ShipyardDockPickerSnapshot(args.RequestId, grids), player);
    }

    private List<ShipyardDockGrid> GetDockPickerGrids(EntityUid console)
    {
        var grids = new List<ShipyardDockGrid>();
        if (_station.GetOwningStation(console) is not { } station || !TryComp<StationDataComponent>(station, out var data))
            return grids;

        foreach (var uid in data.Grids)
        {
            if (!TryComp<MapGridComponent>(uid, out var grid) || !IsLaunchGrid(uid))
                continue;

            List<ShipyardDockPort>? ports = null;
            foreach (var dock in _docking.GetDocks(uid))
            {
                if (!IsPurchaseDock(console, station, dock, out var xform))
                    continue;

                (ports ??= []).Add(new ShipyardDockPort(GetNetEntity(dock), MetaData(dock).EntityName, xform.LocalPosition));
            }

            if (ports == null)
                continue;

            ports.Sort(static (a, b) => a.Dock.CompareTo(b.Dock));
            grids.Add(new ShipyardDockGrid(GetNetEntity(uid), MetaData(uid).EntityName, BuildDockOutline(uid, grid), ports));
        }

        grids.Sort(static (a, b) =>
        {
            var byName = string.CompareOrdinal(a.Name, b.Name);
            return byName != 0 ? byName : a.Grid.CompareTo(b.Grid);
        });
        return grids;
    }

    private ShipyardDockOutline BuildDockOutline(EntityUid uid, MapGridComponent grid)
    {
        if (_dockOutlines.TryGetValue(grid, out var cached) && cached.TileTick == grid.LastTileModifiedTick)
            return cached.Outline;

        const int maxSide = 48;
        var bounds = grid.LocalAABB;
        var tileSize = grid.TileSize;
        var left = (int) MathF.Floor(bounds.Left / tileSize);
        var bottom = (int) MathF.Floor(bounds.Bottom / tileSize);
        var tilesWide = Math.Max(1, (int) MathF.Ceiling(bounds.Right / tileSize) - left);
        var tilesHigh = Math.Max(1, (int) MathF.Ceiling(bounds.Top / tileSize) - bottom);
        var stride = (Math.Max(tilesWide, tilesHigh) - 1) / maxSide + 1;
        var width = (tilesWide - 1) / stride + 1;
        var height = (tilesHigh - 1) / stride + 1;
        var cells = new byte[(width * height + 7) / 8];
        foreach (var tile in _map.GetAllTiles(uid, grid))
        {
            var dx = tile.X - left;
            var dy = tile.Y - bottom;
            if ((uint) dx >= tilesWide || (uint) dy >= tilesHigh)
                continue;

            var index = dx / stride + dy / stride * width;
            cells[index / 8] |= (byte) (1 << (index % 8));
        }

        var outline = new ShipyardDockOutline(new Vector2(left * tileSize, bottom * tileSize), stride * tileSize, width, height, cells);
        _dockOutlines.AddOrUpdate(grid, new CachedDockOutline(grid.LastTileModifiedTick, outline));
        return outline;
    }
}
