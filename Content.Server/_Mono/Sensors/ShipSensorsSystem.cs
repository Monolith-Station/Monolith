using System.Numerics;
using Content.Server._Mono.Detection;
using Content.Server._Mono.Radar;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Content.Shared._Mono.Sensors.Events;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem : EntitySystem
{
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private RadarCountermeasureSystem _chaff = default!;
    [Dependency] private DetectionSystem _detection = default!;

    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(0.5);
    private TimeSpan _nextUpdate = TimeSpan.Zero;

    private EntityQuery<ShipSensorComponent> _sensorQuery;
    private EntityQuery<ApcPowerReceiverComponent> _powerQuery;

    private readonly Dictionary<EntityUid, float> _emissionsCache = new();
    private readonly Dictionary<EntityUid, float> _thermalCache = new();
    private readonly Dictionary<EntityUid, float> _diagonalCache = new();
    private readonly Dictionary<EntityUid, float> _widthCache = new();
    private readonly Dictionary<EntityUid, float> _heightCache = new();

    private readonly Dictionary<EntityUid, Vector2> _gridWorldPos = new();
    private readonly Dictionary<EntityUid, MapId> _gridMapId = new();
    private readonly Dictionary<EntityUid, Angle> _gridWorldRot = new();

    private readonly Dictionary<EntityUid, List<(EntityUid Uid, ShipSensorComponent Sens, TransformComponent Xform)>> _hardwareByGrid = new();
    private readonly Dictionary<MapId, List<EntityUid>> _gridsByMap = new();
    private readonly HashSet<(EntityUid Illuminator, EntityUid Locked)> _illuminationPairs = new();
    private List<(EntityUid Radar, float Sensitivity)> _fcrCandidates = new();
    private HashSet<(EntityUid Radar, EntityUid Locked)> _illuminatingRadars = new();
    private HashSet<(EntityUid Illuminator, EntityUid Locked)> _liveIllumination = new();

    private List<(EntityUid Uid, GridSensorsComponent Sensors)> _observers = new();
    private Dictionary<EntityUid, List<EntityUid>> _installed = new();
    private Dictionary<(MapId Map, string Code), List<(EntityUid Uid, GridSensorsComponent Comp)>> _datalinkByCode = new();
    private Stack<List<(EntityUid Uid, GridSensorsComponent Comp)>> _linkLists = new();
    private readonly Dictionary<NetEntity, SensorContact> _datalinkUnion = new();

    private readonly List<(EntityUid Uid, RadarCountermeasureComponent Comp, Vector2 WorldPos, MapId MapId)> _activeDecoys = new();
    private readonly List<(EntityUid Uid, ShipSensorComponent Sens, TransformComponent Xform)> _emptyHardware = new();

    private float _globalMaxDiagonal;
    private float _globalMaxEmissions;
    private float _globalMaxThermal;

    public override void Initialize()
    {
        base.Initialize();

        _sensorQuery = GetEntityQuery<ShipSensorComponent>();
        _powerQuery = GetEntityQuery<ApcPowerReceiverComponent>();

        SubscribeLocalEvent<GridInitializeEvent>(OnGridInitialized);
        SubscribeLocalEvent<ShipSensorComponent, MapInitEvent>(OnSensorMapInit);
        SubscribeLocalEvent<ShipSensorComponent, GetThermalSignatureEvent>(OnSensorThermalSignature);

        SubscribeLocalEvent<FireControlConsoleComponent, GetRadarSourcesEvent>(OnGetRadarSources);
        SubscribeLocalEvent<ShuttleConsoleComponent, GetRadarSourcesEvent>(OnGetRadarSources);

        Subs.BuiEvents<FireControlConsoleComponent>(SensorsUiKey.Key,
            subs =>
            {
                subs.Event<SensorsToggleHardwareMessage>(OnToggleHardware);
            });

        Subs.BuiEvents<ShuttleConsoleComponent>(SensorsUiKey.Key,
            subs =>
            {
                subs.Event<SensorsToggleHardwareMessage>(OnToggleHardware);
            });

        Subs.BuiEvents<RadarConsoleComponent>(RadarConsoleUiKey.Key,
            subs =>
            {
                subs.Event<SensorsSetEmconMessage>((uid, _, args) =>
                {
                    if (TrySetEmcon(uid, args))
                        RaiseLocalEvent(uid, new SensorsConsoleRefreshEvent());
                });
                subs.Event<SensorsSetArcMessage>((uid, _, args) =>
                {
                    if (TrySetArc(uid, args))
                        RaiseLocalEvent(uid, new SensorsConsoleRefreshEvent());
                });
                subs.Event<SensorsSetDatalinkMessage>((uid, _, args) =>
                {
                    if (TrySetDatalink(uid, args))
                        RaiseLocalEvent(uid, new SensorsConsoleRefreshEvent());
                });
            });
    }

    private void OnGridInitialized(GridInitializeEvent args)
    {
        EnsureComp<GridSensorsComponent>(args.EntityUid);
        EnsureComp<DetectionRangeMultiplierComponent>(args.EntityUid);
    }

    private void OnSensorMapInit(Entity<ShipSensorComponent> ent, ref MapInitEvent args)
    {
        UpdateSensorPowerLoad(ent);
    }

    private void OnSensorThermalSignature(Entity<ShipSensorComponent> ent, ref GetThermalSignatureEvent args)
    {
        if (!ent.Comp.Enabled || !IsSensorPowered(ent) || !ent.Comp.ActiveMode)
            return;

        if (ent.Comp.SensorType is SensorType.ActiveRadar)
            args.Signature += ent.Comp.ActiveThermalSignature;
    }

    private void OnGetRadarSources(EntityUid uid, object component, ref GetRadarSourcesEvent args)
    {
        var gridUid = Transform(uid).GridUid;
        if (gridUid == null)
            return;

        args.Sources ??= [];

        if (_hardwareByGrid.TryGetValue(gridUid.Value, out var hardware) && hardware.Count > 0)
        {
            foreach (var (sensUid, _, _) in hardware)
            {
                args.Sources.Add(sensUid);
            }
        }

        if (args.Sources.Count == 0)
            args.Sources.Add(gridUid.Value);
    }

    private void TrackLock(EntityUid uid, ShipSensorComponent sensor, EntityUid grid, GridSensorsComponent sensors)
    {
        if (sensor.TrackingConsole is not { } console)
            return;

        if (!sensor.CanAutoTrack || !TryComp<FireControlConsoleComponent>(console, out var control) ||
            Transform(console).GridUid != grid ||
            (control.SharedWithShuttle && !_crewRules.AllowsSharedGunnery(grid)))
        {
            sensor.TrackingConsole = null;
            return;
        }

        if (control.LockedTarget is not { } target || !TryComp(target, out TransformComponent? transform) ||
            !_gridWorldPos.TryGetValue(grid, out var origin) || transform.MapID != _gridMapId[grid])
            return;

        var targetGrid = transform.GridUid ?? target;
        var net = GetNetEntity(targetGrid);
        if (!sensors.LocallySensed.Contains(net) || !sensors.Contacts.TryGetValue(net, out var contact) ||
            (contact.Flags & (SensorContactFlags.ActiveRadar | SensorContactFlags.Decoy)) == 0)
            return;

        var delta = (_gridWorldPos.TryGetValue(targetGrid, out var position) ? position : _xform.GetWorldPosition(transform)) - origin;
        if (delta.LengthSquared() < 0.0001f)
            return;

        var angle = MathF.Atan2(delta.Y, delta.X) * (180f / MathF.PI);
        if (sensor.GridRelativeArc)
            angle -= (float)_gridWorldRot[grid].Degrees;

        var offset = (angle % 360f + 360f) % 360f;
        if (MathF.Abs(sensor.ArcOffset - offset) < 0.01f)
            return;

        sensor.ArcOffset = offset;
        Dirty(uid, sensor);
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + UpdateInterval;

        BuildSignatureCaches();
        BuildIlluminationCache();
        BuildDecoyCache();

        _observers.Clear();
        var query = EntityQueryEnumerator<GridSensorsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var sensors, out var xform))
        {
            if (!_gridMapId.ContainsKey(uid))
            {
                if (!_ui.IsUiOpen(uid, RadarConsoleUiKey.Key))
                {
                    if (sensors.Contacts.Count != 0)
                    {
                        sensors.Contacts.Clear();
                        sensors.PreviousContacts.Clear();
                        sensors.LocallySensed.Clear();
                        sensors.MinimumWatts.Clear();
                        sensors.Returns.Clear();
                        Dirty(uid, sensors);
                    }
                    continue;
                }

                _gridWorldPos[uid] = _xform.GetWorldPosition(xform);
                _gridMapId[uid] = xform.MapID;
            }
            else if (_hardwareByGrid.TryGetValue(uid, out var hardware))
            {
                foreach (var (sensorUid, sensor, _) in hardware)
                    TrackLock(sensorUid, sensor, uid, sensors);
            }

            UpdateGridSensors(uid, sensors, xform);
            _observers.Add((uid, sensors));
        }

        ApplyIllumination();
        UpdateSandboxTracks();
        PropagateDatalinks();
        foreach (var (uid, sensors) in _observers)
        {
            var changed = false;
            foreach (var net in sensors.PreviousContacts.Keys)
            {
                if (!sensors.Contacts.ContainsKey(net))
                    changed |= sensors.Returns.Remove(net);
            }

            foreach (var (net, contact) in sensors.Contacts)
            {
                if ((contact.Flags & SensorContactFlags.Lost) != 0)
                {
                    changed |= sensors.Returns.Remove(net);
                    continue;
                }

                var current = new SensorReturn(contact.Level, contact.Flags, contact.LockStrength);
                if (sensors.Returns.TryGetValue(net, out var previous) && previous == current)
                    continue;
                sensors.Returns[net] = current;
                changed = true;
            }

            if (changed)
                Dirty(uid, sensors);
        }
        RefreshOpenConsoles();
    }
}
