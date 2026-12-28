using System.Linq;
using Content.Server._Mono.Ships.Systems;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Content.Shared._Mono.Sensors.Events;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Content.Shared._Mono.Ships.Components.Hullmods;

namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem
{
    [Dependency] private CrewedShuttleSystem _crewRules = default!;

    private bool HasUsableFireControl(EntityUid consoleUid) =>
        TryComp<FireControlConsoleComponent>(consoleUid, out var console) &&
        (!console.SharedWithShuttle || _crewRules.AllowsSharedGunnery(Transform(consoleUid).GridUid));

    private void RefreshOpenConsoles()
    {
        var fcQuery = EntityQueryEnumerator<FireControlConsoleComponent>();
        while (fcQuery.MoveNext(out var consoleUid, out _))
        {
            if (!_ui.IsUiOpen(consoleUid, FireControlConsoleUiKey.Key))
                continue;
            RaiseLocalEvent(consoleUid, new SensorsConsoleRefreshEvent());
        }

        var shuttleQuery = EntityQueryEnumerator<ShuttleConsoleComponent>();
        while (shuttleQuery.MoveNext(out var consoleUid, out _))
        {
            if (!_ui.IsUiOpen(consoleUid, ShuttleConsoleUiKey.Key))
                continue;
            RaiseLocalEvent(consoleUid, new SensorsConsoleRefreshEvent());
        }

        var radarQuery = EntityQueryEnumerator<RadarConsoleComponent>();
        while (radarQuery.MoveNext(out var consoleUid, out _))
        {
            if (!_ui.IsUiOpen(consoleUid, RadarConsoleUiKey.Key))
                continue;
            RaiseLocalEvent(consoleUid, new SensorsConsoleRefreshEvent());
        }
    }

    public void OnUIOpened(EntityUid uid, ShuttleConsoleComponent component, BoundUIOpenedEvent args)
    {
        BuildBuiState(uid);
    }

    private void OnToggleHardware(EntityUid uid, object component, SensorsToggleHardwareMessage args)
    {
        if (!TryGetEntity(args.Sensor, out var sensUid))
            return;

        if (!_sensorQuery.TryGetComponent(sensUid.Value, out var sens))
            return;

        var consoleGrid = SensorOwner(uid);
        if (consoleGrid == null || Transform(sensUid.Value).GridUid != consoleGrid)
            return;

        if (args.Enabled is { } enabled)
            sens.Enabled = enabled;

        if (args.ActiveMode is { } active)
            sens.ActiveMode = active;

        Dirty(sensUid.Value, sens);
        UpdateSensorPowerLoad((sensUid.Value, sens));
        BuildBuiState(uid);
    }

    private EntityUid? SensorOwner(EntityUid consoleUid)
    {
        return TryComp<RadarConsoleComponent>(consoleUid, out var radar) && radar.FollowEntity
            ? consoleUid : Transform(consoleUid).GridUid;
    }

    public SensorsBuiState? BuildBuiState(EntityUid consoleUid)
    {
        var gridUid = SensorOwner(consoleUid);
        if (gridUid == null || !TryComp<GridSensorsComponent>(gridUid, out var sensors))
            return null;

        var state = new SensorsBuiState
        {
            FireControl = HasUsableFireControl(consoleUid),
            DatalinkCodes = sensors.DatalinkCodes.ToList()
        };

        foreach (var (_, contact) in sensors.Contacts)
        {
            if ((contact.Flags & SensorContactFlags.Lost) != 0 ||
                !TryGetEntity(contact.TargetGrid, out var targetUid) ||
                !TryComp<MapGridComponent>(targetUid, out var targetGrid))
            {
                state.Contacts.Add(new SensorContactDto
                {
                    Target = contact.TargetGrid,
                    Name = contact.Designation,
                    Range = contact.Range,
                    BearingDegrees = Bearing(contact.WorldPosition - _gridWorldPos.GetValueOrDefault(gridUid.Value)),
                    Sources = contact.Flags,
                    Rcs = 0f,
                    IrSignature = 0f,
                    ActiveRadarWatts = 0f,
                    LastSeen = contact.LastSeen,
                    IsDatalink = IsDatalinkOnly(contact.Flags),
                    IsIlluminator = false,
                });
                continue;
            }

            state.Contacts.Add(ToDto(contact, targetUid.Value, targetGrid, gridUid.Value, sensors));
        }

        if (!_installed.TryGetValue(gridUid.Value, out var installed) || installed.Count == 0)
            return state;

        foreach (var sensUid in installed)
        {
            if (!_sensorQuery.TryGetComponent(sensUid, out var sens) || Transform(sensUid).GridUid != gridUid)
                continue;

            state.Hardware.Add(new SensorHardwareDto
            {
                Entity = GetNetEntity(sensUid),
                Name = MetaData(sensUid).EntityName,
                SensorType = sens.SensorType,
                Enabled = sens.Enabled,
                ActiveMode = sens.ActiveMode,
                Powered = IsSensorPowered(sensUid),
                Sensitivity = sens.Sensitivity,
                ArcDegrees = sens.ArcDegrees,
                ArcOffset = sens.ArcOffset,
                ArcConfigurable = sens.ArcConfigurable,
                GridRelativeArc = sens.GridRelativeArc,
                CanAutoTrack = sens.CanAutoTrack,
                AutoTrack = sens.TrackingConsole != null,
                TransmitWatts = sens.SensorType switch
                {
                    SensorType.ActiveRadar => SensitivityToRadarWatts(sens.Sensitivity),
                    _ => 0f,
                },
            });
        }

        var gridXform = Transform(gridUid.Value);
        state.GridWorldRotationDegrees = (float)_xform.GetWorldRotation(gridXform).Degrees;

        EntityUid? bestRadar = null;
        var bestResistance = float.MaxValue;
        if (_hardwareByGrid.TryGetValue(gridUid.Value, out var hardware))
        {
            foreach (var (sensUid, sens, _) in hardware)
            {
                if (sens.SensorType != SensorType.ActiveRadar)
                    continue;

                if (sens.ActiveMode)
                {
                    if (sens.ChaffResistance < bestResistance || bestRadar == null)
                    {
                        bestResistance = sens.ChaffResistance;
                        bestRadar = sensUid;
                    }
                }
                else if (bestRadar == null)
                {
                    bestResistance = sens.ChaffResistance;
                    bestRadar = sensUid;
                }
            }
        }

        state.ChaffArcs = bestRadar != null
            ? _chaff.BuildInterferenceArcs(bestRadar.Value, bestResistance)
            : _chaff.BuildInterferenceArcs(gridUid.Value, 0.25f);

        return state;
    }

    private static bool IsDatalinkOnly(SensorContactFlags flags)
    {
        return (flags & ~SensorContactFlags.Lost) == SensorContactFlags.Datalink;
    }

    private void UpdateSensorPowerLoad(Entity<ShipSensorComponent> ent)
    {
        if (!_powerQuery.TryGetComponent(ent, out var reciever))
            return;

        if (!ent.Comp.Enabled)
        {
            _power.SetLoad(reciever, 0);
            return;
        }

        var newLoad = ent.Comp.ActiveMode ? ent.Comp.PowerDrawActive : ent.Comp.PowerDraw;
        _power.SetLoad(reciever, newLoad);
    }

    public bool IsSensorPowered(EntityUid uid)
    {
        return !_powerQuery.HasComponent(uid) || _power.IsPowered(uid);
    }

    public static float SensitivityToRadarWatts(float sensitivity)
    {
        return MathF.Max(0f, sensitivity) * 25_000f;
    }

    private static float Bearing(System.Numerics.Vector2 delta)
    {
        return (540f - (float)delta.ToWorldAngle().Degrees) % 360f;
    }

    private SensorContactDto ToDto(SensorContact c, EntityUid targetUid, MapGridComponent targetGrid, EntityUid fromUid, GridSensorsComponent sensors)
    {
        _thermalCache.TryGetValue(targetUid, out var ir);
        if (ir <= 0f && TryComp<ThermalSignatureComponent>(targetUid, out var heat))
            ir = MathF.Max(heat.TotalHeat, 0f);

        var flags = c.Flags;

        var receiver = Transform(fromUid).GridUid ?? fromUid;
        var illuminating = _liveIllumination.Contains((targetUid, receiver));

        var bearingDegrees = Bearing(c.WorldPosition - _gridWorldPos.GetValueOrDefault(fromUid));

        var sentRcs = 0f;
        if ((c.Flags & SensorContactFlags.ActiveRadar) != 0)
            sentRcs = targetGrid.LocalAABB.Width * targetGrid.LocalAABB.Height;
        var sentIr = 0f;
        if ((c.Flags & SensorContactFlags.Infrared) != 0)
            sentIr = ir;
        var sentEm = 0f;
        List<EntProtoId>? emitters = null;
        if ((flags & SensorContactFlags.PassiveRadar) != 0 && _hardwareByGrid.TryGetValue(targetUid, out var hardware))
        {
            var minimum = sensors.MinimumWatts.GetValueOrDefault(c.TargetGrid, float.PositiveInfinity);
            var emconReductionCoefficient = 1f;
            if(TryComp<ShipRadarEmissionReductionGridComponent>(targetUid, out var emcon)){ // Hullmod
                emconReductionCoefficient = emcon.ReductionCoefficient;
            }
            foreach (var (uid, sensor, _) in hardware)
            {
                if (sensor.SensorType != SensorType.ActiveRadar || !sensor.ActiveMode)
                    continue;
                var watts = SensitivityToRadarWatts(sensor.Sensitivity);
                watts *= emconReductionCoefficient;
                if (watts < minimum && !(illuminating && _illuminatingRadars.Contains((uid, receiver))))
                    continue;
                sentEm = MathF.Max(sentEm, watts);
                if (!TryComp(uid, out MetaDataComponent? meta) || meta.EntityPrototype is not { } proto)
                    continue;
                emitters ??= new();
                emitters.Add(proto.ID);
            }
        }

        //Apply any hullmod effects target grid could have
        if(TryComp<ShipRadarCrossSectionReducedGridComponent>(targetUid, out var coating))
            sentRcs *= coating.ReductionCoefficient;

        return new SensorContactDto
        {
            Target = c.TargetGrid,
            Name = c.Designation,
            Range = c.Range,
            Emitters = emitters?.ToArray(),
            BearingDegrees = bearingDegrees,
            Sources = flags,
            Rcs = sentRcs,
            IrSignature = sentIr,
            ActiveRadarWatts = sentEm,
            LastSeen = c.LastSeen,
            IsDatalink = IsDatalinkOnly(flags),
            IsIlluminator = illuminating
        };
    }

    public bool TrySetEmcon(EntityUid consoleUid, SensorsSetEmconMessage msg)
    {
        if (!TryGetEntity(msg.Sensor, out var sensUid))
            return false;

        if (!_sensorQuery.TryGetComponent(sensUid.Value, out var sens))
            return false;

        var consoleGrid = SensorOwner(consoleUid);
        if (consoleGrid == null || Transform(sensUid.Value).GridUid != consoleGrid)
            return false;

        if (msg.AutoTrack is { } auto)
        {
            if (auto && (!sens.CanAutoTrack || !HasUsableFireControl(consoleUid)))
                return false;

            sens.TrackingConsole = auto ? consoleUid : null;
        }

        SetEmcon((sensUid.Value, sens), msg.Enabled, msg.ActiveMode);
        return true;
    }

    public void SetEmcon(Entity<ShipSensorComponent> sensor, bool? enabled, bool? activeMode)
    {
        var nextEnabled = enabled ?? sensor.Comp.Enabled;
        var nextActive = sensor.Comp.SensorType == SensorType.ActiveRadar && activeMode is { } active
            ? active
            : sensor.Comp.ActiveMode;
        if (nextEnabled == sensor.Comp.Enabled && nextActive == sensor.Comp.ActiveMode)
            return;

        sensor.Comp.Enabled = nextEnabled;
        sensor.Comp.ActiveMode = nextActive;
        Dirty(sensor);
        UpdateSensorPowerLoad(sensor);
    }

    public bool TrySetArc(EntityUid consoleUid, SensorsSetArcMessage msg)
    {
        if (!TryGetEntity(msg.Sensor, out var sensUid))
            return false;

        if (!_sensorQuery.TryGetComponent(sensUid.Value, out var sens))
            return false;

        var consoleGrid = SensorOwner(consoleUid);
        if (consoleGrid == null || Transform(sensUid.Value).GridUid != consoleGrid)
            return false;

        return TrySetArc((sensUid.Value, sens), msg.ArcOffsetDegrees);
    }

    public bool TrySetArc(Entity<ShipSensorComponent> sensor, float degrees)
    {
        if (!sensor.Comp.ArcConfigurable || sensor.Comp.TrackingConsole != null || !float.IsFinite(degrees))
            return false;

        var offset = degrees % 360f;
        if (offset < 0f)
            offset += 360f;
        if (sensor.Comp.ArcOffset == offset)
            return true;

        sensor.Comp.ArcOffset = offset;
        Dirty(sensor);
        return true;
    }

    public bool TrySetDatalink(EntityUid consoleUid, SensorsSetDatalinkMessage msg)
    {
        var gridUid = SensorOwner(consoleUid);
        if (gridUid == null || !TryComp<GridSensorsComponent>(gridUid, out var sensors))
            return false;

        sensors.DatalinkCodes = msg.Codes
            .Select(NormalizeCode)
            .Where(static c => c.Length > 0)
            .Distinct()
            .Take(SensorsBuiState.MaxDatalinkCodes)
            .ToHashSet();

        return true;
    }

    private static string NormalizeCode(string code)
    {
        return code.Trim().ToUpperInvariant();
    }
}
