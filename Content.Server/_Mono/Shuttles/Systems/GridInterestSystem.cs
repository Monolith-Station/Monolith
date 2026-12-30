using Content.Server.Shuttles;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Robust.Server.GameStates;
using Robust.Shared.GameStates;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Shuttles.Systems;

public sealed partial class GridInterestSystem : EntitySystem
{
    [Dependency] private PvsOverrideSystem _pvs = default!;
    [Dependency] private DetectionSystem _detection = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    private HashSet<(EntityUid Viewer, EntityUid Source)> _readers = new();
    private HashSet<(EntityUid Viewer, EntityUid Source)> _previous = new();
    private List<EntityUid> _droneDetectors = new();

    public override void Initialize()
    {
        base.Initialize();
        _pvs.CullGrids = true;
        _pvs.RetainGridRoots = true;
        SubscribeLocalEvent<ExpandGridPvsEvent>(OnExpand);
        SubscribeLocalEvent<GridSensorsComponent, ComponentGetStateAttemptEvent>(OnSensorState);
    }

    private static bool IsNavigation(Enum key) =>
        key is ShuttleConsoleUiKey.Key or FireControlConsoleUiKey.Key or RadarConsoleUiKey.Key or DroneConsoleUiKey.Key;

    public override void Update(float frameTime)
    {
        (_readers, _previous) = (_previous, _readers);
        _readers.Clear();
        var query = EntityQueryEnumerator<UserInterfaceUserComponent>();
        while (query.MoveNext(out var viewer, out var user))
        {
            foreach (var (console, keys) in user.OpenInterfaces)
            {
                foreach (var key in keys)
                {
                    if (!IsNavigation(key))
                        continue;

                    if (TryComp<GridSensorsComponent>(console, out var portable))
                        AddReader(viewer, console, portable);
                    else if (TryComp(console, out TransformComponent? xform) && xform.GridUid is { } grid && xform.Anchored)
                        AddReader(viewer, grid);

                    if (key is not DroneConsoleUiKey.Key ||
                        !_ui.TryGetUiState<DroneConsoleBoundUserInterfaceState>(console, key, out var drones))
                        continue;

                    foreach (var (_, drone) in drones.LinkedDrones)
                    {
                        if (TryGetEntity(drone, out var remote))
                            AddReader(viewer, remote.Value);
                    }
                }
            }
        }
    }

    private void AddReader(EntityUid viewer, EntityUid source, GridSensorsComponent? sensors = null)
    {
        if (_readers.Add((viewer, source)) && !_previous.Contains((viewer, source)) && Resolve(source, ref sensors, false))
            Dirty(source, sensors);
    }

    private void OnSensorState(Entity<GridSensorsComponent> ent, ref ComponentGetStateAttemptEvent args)
    {
        if (args.Player != null && (args.Player.AttachedEntity is not { } viewer || !_readers.Contains((viewer, ent.Owner))))
            args.Cancelled = true;
    }

    private void OnExpand(ref ExpandGridPvsEvent args)
    {
        if (TryComp<UserInterfaceUserComponent>(args.Session.AttachedEntity, out var user))
        {
            foreach (var (console, keys) in user.OpenInterfaces)
            {
                foreach (var key in keys)
                {
                    if (IsNavigation(key))
                        AddContacts(console, key, args.Grids);
                }
            }
        }

        var shields = GetEntityQuery<ShipShieldedComponent>();
        foreach (var grid in args.Grids)
        {
            if (shields.TryComp(grid, out var shield) && !TerminatingOrDeleted(shield.Shield))
                args.Attachments.Add(shield.Shield);
        }
    }

    private void AddContacts(EntityUid console, Enum key, HashSet<EntityUid> grids)
    {
        if (!TryComp(console, out TransformComponent? origin))
            return;

        if (TryComp<DroneConsoleComponent>(console, out var drone) &&
            TryComp(drone.Entity, out TransformComponent? target) && target.GridUid is { } remote)
            grids.Add(remote);

        _droneDetectors.Clear();
        if (key is DroneConsoleUiKey.Key &&
            _ui.TryGetUiState<DroneConsoleBoundUserInterfaceState>(console, key, out var drones))
        {
            foreach (var (_, linked) in drones.LinkedDrones)
            {
                if (TryGetEntity(linked, out var detector))
                    _droneDetectors.Add(detector.Value);
            }
        }

        var labels = GetEntityQuery<IFFComponent>();
        var query = AllEntityQuery<MapGridComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var grid, out var transform))
        {
            if (grids.Contains(uid) || transform.MapUid == null || transform.MapUid == uid ||
                transform.MapID != origin.MapID && key is not (ShuttleConsoleUiKey.Key or DroneConsoleUiKey.Key))
                continue;

            if (!_detection.IsIffInRange(uid, console, _droneDetectors))
                continue;

            if (key is not DroneConsoleUiKey.Key && labels.TryComp(uid, out var iff) &&
                (iff.Flags & (IFFFlags.Hide | IFFFlags.HideLabel)) != 0 &&
                _detection.IsGridDetected((uid, grid), console) == DetectionLevel.Undetected)
                continue;

            grids.Add(uid);
        }
    }
}
