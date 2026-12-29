using Content.Server._Mono.Sensors;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Drone;
using Content.Shared._Mono.Sensors;
using Content.Shared.Interaction;
using Robust.Shared.Timing;

namespace Content.Server._Crescent.DroneControl;

public sealed partial class DroneControlSystem
{
    [Dependency] private ShipSensorsSystem _shipSensors = default!;
    [Dependency] private SharedInteractionSystem _sensorInteraction = default!;
    [Dependency] private IGameTiming _sensorTiming = default!;

    private const double SensorRequestInterval = 0.5;
    private Dictionary<(EntityUid Console, EntityUid Actor), TimeSpan> _nextSensorRequest = new();
    private Dictionary<(EntityUid Console, EntityUid Actor), TimeSpan> _nextBulkDatalink = new();

    private void InitializeSensors()
    {
        Subs.BuiEvents<DroneControlConsoleComponent>(DroneConsoleUiKey.Key, subs =>
        {
            subs.Event<DroneSensorsRequest>(OnDroneSensorsRequest);
            subs.Event<DroneSensorsSetEmcon>(OnDroneSensorsEmcon);
            subs.Event<DroneSensorsSetArc>(OnDroneSensorsArc);
            subs.Event<DroneSensorsSetDatalink>(OnDroneSensorsDatalink);
            subs.Event<BoundUIClosedEvent>(OnDroneSensorsClosed);
        });
    }

    private void OnDroneSensorsRequest(Entity<DroneControlConsoleComponent> console, ref DroneSensorsRequest args)
    {
        if (!_ui.IsUiOpen(console.Owner, DroneConsoleUiKey.Key, args.Actor))
            return;

        SendDroneSensors(console, args.Actor, args.Drone, GetDroneSensorsTarget(console, args.Actor, args.Drone));
    }

    private void OnDroneSensorsClosed(Entity<DroneControlConsoleComponent> console, ref BoundUIClosedEvent args)
    {
        _nextSensorRequest.Remove((console.Owner, args.Actor));
        _nextBulkDatalink.Remove((console.Owner, args.Actor));
    }

    private void OnDroneSensorsEmcon(Entity<DroneControlConsoleComponent> console, ref DroneSensorsSetEmcon args)
    {
        var drone = GetDroneSensorsTarget(console, args.Actor, args.Drone);
        if (drone is { } uid)
        {
            _shipSensors.TrySetEmcon(uid, new SensorsSetEmconMessage
            {
                Sensor = args.Sensor,
                Enabled = args.Enabled,
                ActiveMode = args.ActiveMode,
            });
        }

        SendDroneSensors(console, args.Actor, args.Drone, drone);
    }

    private void OnDroneSensorsArc(Entity<DroneControlConsoleComponent> console, ref DroneSensorsSetArc args)
    {
        var drone = GetDroneSensorsTarget(console, args.Actor, args.Drone);
        if (drone is { } uid)
        {
            _shipSensors.TrySetArc(uid, new SensorsSetArcMessage
            {
                Sensor = args.Sensor,
                ArcOffsetDegrees = args.ArcOffsetDegrees,
            });
        }

        SendDroneSensors(console, args.Actor, args.Drone, drone);
    }

    private void OnDroneSensorsDatalink(Entity<DroneControlConsoleComponent> console, ref DroneSensorsSetDatalink args)
    {
        var drone = GetDroneSensorsTarget(console, args.Actor, args.Drone);
        if (drone is { } uid && args.Codes is { Count: <= SensorsBuiState.MaxDatalinkCodes } && !args.Codes.Contains(null!))
        {
            var message = new SensorsSetDatalinkMessage { Codes = args.Codes };
            if (args.All)
            {
                var key = (console.Owner, args.Actor);
                var now = _sensorTiming.CurTime;
                if (_nextBulkDatalink.TryGetValue(key, out var next) && now < next)
                    return;

                _nextBulkDatalink[key] = now + TimeSpan.FromSeconds(SensorRequestInterval);
                var (applied, skipped) = ApplyDatalinkToLinkedDrones(console, message);
                var feedback = skipped == 0 ? "drone-control-datalink-applied" : "drone-control-datalink-partial";
                _popup.PopupEntity(Loc.GetString(feedback, ("applied", applied), ("skipped", skipped)), console, args.Actor);
            }
            else
            {
                _shipSensors.TrySetDatalink(uid, message);
            }
        }

        SendDroneSensors(console, args.Actor, args.Drone, drone);
    }

    public (int Applied, int Skipped) ApplyDatalinkToLinkedDrones(Entity<DroneControlConsoleComponent> console, SensorsSetDatalinkMessage message)
    {
        var visited = new HashSet<EntityUid>();
        var applied = 0;
        var skipped = 0;
        foreach (var drone in _deviceList.GetAllDevices(console))
        {
            if (!HasComp<DroneControlComponent>(drone) || !TryComp<TransformComponent>(drone, out var xform) || xform.GridUid is not { } grid)
                continue;

            if (!IsDroneLinked(console, drone) || !_power.IsPowered(drone))
            {
                skipped++;
                continue;
            }

            if (!visited.Add(grid))
                continue;

            if (_shipSensors.TrySetDatalink(drone, message))
                applied++;
            else
                skipped++;
        }

        return (applied, skipped);
    }

    private EntityUid? GetDroneSensorsTarget(Entity<DroneControlConsoleComponent> console, EntityUid actor, NetEntity netDrone)
    {
        return _power.IsPowered(console) && CanAccessDroneSensorsConsole(console, actor) &&
            TryGetEntity(netDrone, out var drone) && IsDroneLinked(console, drone.Value) && _power.IsPowered(drone.Value)
            ? drone : null;
    }

    private bool CanAccessDroneSensorsConsole(EntityUid console, EntityUid actor)
    {
        var key = DroneConsoleUiKey.Key;
        if (!_ui.IsUiOpen(console, key, actor) || !_ui.TryGetInterfaceData(console, key, out var data) ||
            !TryComp<TransformComponent>(actor, out var actorXform) || !TryComp<TransformComponent>(console, out var consoleXform) ||
            actorXform.MapID != consoleXform.MapID)
            return false;

        var check = new BoundUserInterfaceCheckRangeEvent((console, consoleXform), key, data, (actor, actorXform));
        RaiseLocalEvent(console, ref check, true);
        return check.Result switch
        {
            BoundUserInterfaceRangeResult.Pass => true,
            BoundUserInterfaceRangeResult.Fail => false,
            _ => _sensorInteraction.InRangeAndAccessible((actor, actorXform), (console, consoleXform), data.InteractionRange),
        };
    }

    private void SendDroneSensors(EntityUid console, EntityUid actor, NetEntity netDrone, EntityUid? drone)
    {
        var key = (console, actor);
        var now = _sensorTiming.CurTime;
        if (_nextSensorRequest.TryGetValue(key, out var next) && now < next)
            return;

        _nextSensorRequest[key] = now + TimeSpan.FromSeconds(SensorRequestInterval);
        var state = drone is { } uid ? _shipSensors.BuildBuiState(uid) : null;
        if (state != null)
            state.FireControl = false;

        _ui.ServerSendUiMessage(console, DroneConsoleUiKey.Key, new DroneSensorsSnapshot(netDrone, state), actor);
    }
}
