using Content.Server._Mono.Drone.Components;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.Power.EntitySystems;
using Content.Shared._Crescent.DroneControl;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.DeviceNetwork.Systems;
using Content.Shared.Examine;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Drone.EntitySystems;

public sealed partial class DronePointSystem : EntitySystem
{
    [Dependency] private DeviceListSystem _devices = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private SharedMapSystem _map = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DronePointServerComponent, ExaminedEvent>(OnExamined);
    }

    private void OnExamined(EntityUid uid, DronePointServerComponent component, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || Transform(uid).GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return;

        var (capacity, tilesPerPoint) = GetCapacity(grid, mapGrid);
        var used = GetUsedPoints(grid, mapGrid, tilesPerPoint);
        args.PushMarkup(Loc.GetString("drone-point-server-examine", ("used", used), ("capacity", capacity)));
    }

    public bool CanIssueOrders(Entity<DroneControlConsoleComponent> console)
    {
        if (console.Comp.IgnoreDronePoints)
            return true;

        if (Transform(console).GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return false;

        var (capacity, tilesPerPoint) = GetCapacity(grid, mapGrid);
        return capacity > 0 && GetUsedPoints(grid, mapGrid, tilesPerPoint) <= capacity;
    }

    public bool TryPreparePurchase(EntityUid carrier, EntityUid drone, out EntityUid? console, out EntityUid? controller)
    {
        console = null;
        controller = null;
        if (!TryComp<MapGridComponent>(carrier, out var carrierGrid) || !TryComp<MapGridComponent>(drone, out var droneGrid))
            return true;

        foreach (var (uid, _) in GetGridEntities<DroneControlComponent>(drone, droneGrid))
        {
            if (!HasComp<DeviceNetworkComponent>(uid))
                continue;

            controller = uid;
            break;
        }

        if (controller == null)
            return true;

        var foundConsole = false;
        foreach (var (uid, control) in GetGridEntities<DroneControlConsoleComponent>(carrier, carrierGrid))
        {
            if (control.IgnoreDronePoints || !TryComp<DeviceListComponent>(uid, out var devices))
                continue;

            foundConsole = true;
            if (devices.Devices.Count >= devices.DeviceLimit)
                continue;

            console = uid;
            break;
        }

        if (!foundConsole)
            return true;

        var (capacity, tilesPerPoint) = GetCapacity(carrier, carrierGrid);
        return console != null && GetUsedPoints(carrier, carrierGrid, tilesPerPoint) + GetCost(drone, droneGrid, tilesPerPoint) <= capacity;
    }

    public void LinkPurchase(EntityUid console, EntityUid controller)
    {
        if (!TryComp<DroneControlComponent>(controller, out var control))
            return;

        if (_devices.UpdateDeviceList(console, [controller], merge: true) == DeviceListUpdateResult.UpdateOk)
            control.Autolinked = true;
    }

    private (int Capacity, int TilesPerPoint) GetCapacity(EntityUid grid, MapGridComponent mapGrid)
    {
        var capacity = 0;
        var tilesPerPoint = int.MaxValue;
        foreach (var (uid, server) in GetGridEntities<DronePointServerComponent>(grid, mapGrid))
        {
            if (!Transform(uid).Anchored || !_power.IsPowered(uid))
                continue;

            capacity += server.Capacity;
            tilesPerPoint = Math.Min(tilesPerPoint, Math.Max(1, server.TilesPerPoint));
        }

        return (capacity, tilesPerPoint == int.MaxValue ? 30 : tilesPerPoint);
    }

    private int GetUsedPoints(EntityUid grid, MapGridComponent mapGrid, int tilesPerPoint)
    {
        var counted = new HashSet<EntityUid>();
        var points = 0;
        foreach (var (console, control) in GetGridEntities<DroneControlConsoleComponent>(grid, mapGrid))
        {
            if (control.IgnoreDronePoints || !TryComp<DeviceListComponent>(console, out var list))
                continue;

            foreach (var device in list.Devices)
            {
                if (!HasComp<DroneControlComponent>(device) || !TryComp<TransformComponent>(device, out var xform) ||
                    xform.GridUid is not { } drone || drone == grid || !counted.Add(drone) ||
                    !TryComp<MapGridComponent>(drone, out var droneGrid))
                    continue;

                points += GetCost(drone, droneGrid, tilesPerPoint);
            }
        }

        return points;
    }

    private int GetCost(EntityUid uid, MapGridComponent grid, int tilesPerPoint)
    {
        var tiles = 0;
        foreach (var tile in _map.GetAllTiles(uid, grid))
        {
            if (!tile.Tile.IsEmpty)
                tiles++;
        }

        return Math.Max(1, (tiles + tilesPerPoint - 1) / tilesPerPoint);
    }

    private HashSet<Entity<T>> GetGridEntities<T>(EntityUid grid, MapGridComponent mapGrid) where T : IComponent
    {
        var entities = new HashSet<Entity<T>>();
        _lookup.GetLocalEntitiesIntersecting(grid, mapGrid.LocalAABB, entities);
        entities.RemoveWhere(ent => TerminatingOrDeleted(ent) || Transform(ent).GridUid != grid);
        return entities;
    }
}
