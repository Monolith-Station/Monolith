using Content.Server._Mono.Drone.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private DronePointSystem _dronePoints = default!;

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

    private List<(NetEntity Dock, string Name, int X, int Y)> GetPurchaseDocks(EntityUid console)
    {
        var docks = new List<(NetEntity, string, int, int)>();
        if (_station.GetOwningStation(console) is not { } station || !TryComp<StationDataComponent>(station, out var data))
            return docks;

        foreach (var grid in data.Grids)
        {
            if (!HasComp<MapGridComponent>(grid) || !IsLaunchGrid(grid))
                continue;

            foreach (var dock in _docking.GetDocks(grid))
            {
                if (IsPurchaseDock(console, station, dock, out var xform))
                    docks.Add((GetNetEntity(dock), MetaData(grid).EntityName, (int) MathF.Floor(xform.LocalPosition.X), (int) MathF.Floor(xform.LocalPosition.Y)));
            }
        }

        return docks;
    }
}
