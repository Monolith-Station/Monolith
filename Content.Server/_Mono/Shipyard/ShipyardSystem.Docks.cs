using System.Numerics;
using Content.Server._Mono.Drone.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._Mono.GridEdgeMarker;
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
    private HashSet<Entity<GridEdgeMarkerComponent>> _dockEdgeMarkers = new();
    private List<(Vector2i Position, int TileId)> _dockTiles = new();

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
            grids.Add(new ShipyardDockGrid(GetNetEntity(uid), MetaData(uid).EntityName, BuildDockOutline(uid, grid),
                GetDockEdgeVertices(uid, grid), ports));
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

        _dockTiles.Clear();
        foreach (var tile in _map.GetAllTiles(uid, grid))
            _dockTiles.Add((tile.GridIndices, tile.Tile.TypeId));

        _dockTiles.Sort(static (a, b) =>
        {
            var row = a.Position.Y.CompareTo(b.Position.Y);
            return row != 0 ? row : a.Position.X.CompareTo(b.Position.X);
        });

        var runs = new List<ShipyardDockTileRun>();
        for (var i = 0; i < _dockTiles.Count;)
        {
            var (start, tileId) = _dockTiles[i++];
            var length = 1;
            while (i < _dockTiles.Count && _dockTiles[i] == (new Vector2i(start.X + length, start.Y), tileId))
            {
                length++;
                i++;
            }
            runs.Add(new ShipyardDockTileRun(start, length, tileId));
        }

        var outline = new ShipyardDockOutline(grid.TileSize, runs);
        _dockOutlines.AddOrUpdate(grid, new CachedDockOutline(grid.LastTileModifiedTick, outline));
        return outline;
    }

    private List<Vector2> GetDockEdgeVertices(EntityUid uid, MapGridComponent grid)
    {
        _dockEdgeMarkers.Clear();
        _lookup.GetLocalEntitiesIntersecting(uid, grid.LocalAABB, _dockEdgeMarkers);
        var vertices = new List<Vector2>(_dockEdgeMarkers.Count * 2);
        foreach (var marker in _dockEdgeMarkers)
        {
            var xform = Transform(marker);
            if (xform.ParentUid != uid)
                continue;

            vertices.Add(xform.LocalPosition + xform.LocalRotation.RotateVec(marker.Comp.Begin) * grid.TileSize);
            vertices.Add(xform.LocalPosition + xform.LocalRotation.RotateVec(marker.Comp.End) * grid.TileSize);
        }
        return vertices;
    }
}
