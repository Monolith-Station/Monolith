using Content.Server._EinsteinEngines.Language;
using Content.Server._Mono.Crocus;
using Content.Server.Chat.Systems;
using Content.Server.Destructible;
using Content.Server.Power.Components;
using Content.Server.Speech;
using Content.Server.Speech.Components;
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Chat;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Mind.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.NightVision;
using Content.Shared.Pinpointer;
using Content.Shared.Radio.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem
{
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private CrocusOperationsSystem _ops = default!;
    [Dependency] private DestructibleSystem _destructible = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private LanguageSystem _language = default!;
    [Dependency] private MovementSpeedModifierSystem _speed = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedNightVisionSystem _nightVision = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    private GasMixture _airSample = new(Atmospherics.CellVolume);

    private void InitializePlant()
    {
        SubscribeLocalEvent<ArmoredVehicleComponent, ListenEvent>(OnOutside);
        SubscribeLocalEvent<VehiclePlantComponent, ListenEvent>(OnInside);
        Subs.BuiEvents<ArmoredDriverSeatComponent>(VehicleUiKey.Display, subs =>
        {
            subs.Event<VehicleControlMessage>(OnControl);
        });
    }

    private float Mass(EntityUid uid)
    {
        var mass = TryComp<PhysicsComponent>(uid, out var body) ? body.FixturesMass : 0f;
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
            mass += Mass(child);
        return mass;
    }

    private float Payload(ArmoredVehicleComponent vehicle)
    {
        if (vehicle.Interior is not { } map || TerminatingOrDeleted(map))
            return 0;
        var total = 0f;
        foreach (var item in Contents(map))
            total += Mass(item);
        return total;
    }

    private bool Fits(Entity<ArmoredVehicleComponent> hull, EntityUid user, bool hatch)
    {
        var mass = Payload(hull.Comp) + Mass(user);
        if (!hatch && TryComp<PullerComponent>(user, out var puller) && puller.Pulling is { } cargo)
            mass += Mass(cargo);
        if (mass <= hull.Comp.Capacity)
            return true;
        _popup.PopupEntity(Loc.GetString("armored-vehicle-overload"), hull, user);
        return false;
    }

    private void Transfer(EntityUid user, MapCoordinates destination, bool ramp)
    {
        if (TryComp<PullerComponent>(user, out var puller) && puller.Pulling is { } cargo &&
            TryComp<PullableComponent>(cargo, out var pullable) && _pulling.TryStopPull(cargo, pullable, user) &&
            ramp && !Transform(cargo).Anchored && !_buckle.IsBuckled(cargo))
            _transform.SetMapCoordinates(cargo, destination);
        _transform.SetMapCoordinates(user, destination);
    }

    private void OnControl(EntityUid seat, ArmoredDriverSeatComponent component, VehicleControlMessage args)
    {
        if (!TryHull(seat, out var hull) || hull.Comp.Driver != args.Actor || hull.Comp.DriverSeat != seat ||
            !TryComp<ArmoredHullComponent>(hull, out var engine))
            return;

        var vehicle = hull.Comp;
        switch (args.Control)
        {
            case VehicleControl.Engine:
                SetEngine(hull, !engine.EngineRunning);
                break;
            case VehicleControl.Headlights when engine.EngineRunning:
                SetHeadlights(hull, !vehicle.Headlights);
                PlayCabin(hull, vehicle.RelaySound);
                break;
            case VehicleControl.NightVision when engine.EngineRunning:
                SetNightVision(hull, !vehicle.NightVision);
                PlayCabin(hull, vehicle.OpticsSound);
                break;
            case VehicleControl.HatchLock:
            case VehicleControl.RampLock:
                ToggleLock(hull, args.Control == VehicleControl.HatchLock);
                break;
            case VehicleControl.Exchange:
                vehicle.AirMode = vehicle.AirMode switch
                {
                    VehicleAirMode.Recirculate => VehicleAirMode.Filter,
                    VehicleAirMode.Filter => VehicleAirMode.Vent,
                    _ => VehicleAirMode.Recirculate,
                };
                PlayCabin(hull, vehicle.VentSound);
                break;
            case VehicleControl.Climate:
                vehicle.Climate = !vehicle.Climate;
                PlayCabin(hull, vehicle.RelaySound);
                break;
            case VehicleControl.Heater:
            case VehicleControl.Cooler:
                vehicle.Target = Math.Clamp(vehicle.Target + (args.Control == VehicleControl.Heater ? 1 : -1),
                    vehicle.MinimumTarget, vehicle.MaximumTarget);
                break;
            case VehicleControl.Line:
                vehicle.Line = !vehicle.Line;
                PlayBoth(hull, vehicle.Line ? vehicle.ConnectSound : vehicle.DisconnectSound);
                if (vehicle.Line)
                {
                    EnsureComp<ActiveListenerComponent>(hull).Range = vehicle.PhoneRange;
                    EnsureComp<ActiveListenerComponent>(vehicle.Plant).Range = vehicle.PhoneRange;
                }
                else
                {
                    RemComp<ActiveListenerComponent>(hull);
                    RemComp<ActiveListenerComponent>(vehicle.Plant);
                }
                break;
            case VehicleControl.Telecom:
                vehicle.Telecom = !vehicle.Telecom;
                PlayCabin(hull, vehicle.RelaySound);
                SetTelecom(hull, engine.EngineRunning && vehicle.Telecom);
                break;
            case VehicleControl.Map:
                if (_ops.CanUseVehicleMap(hull, args.Actor))
                    _ui.OpenUi(hull.Owner, StationMapUiKey.Key, args.Actor);
                break;
        }
        UpdateDisplay(hull);
    }

    private void SetHeadlights(Entity<ArmoredVehicleComponent> hull, bool enabled)
    {
        if (hull.Comp.Headlights == enabled)
            return;

        hull.Comp.Headlights = enabled;
        _lights.SetEnabled(hull, enabled);
    }

    private void SetNightVision(Entity<ArmoredVehicleComponent> hull, bool enabled)
    {
        if (hull.Comp.NightVision == enabled)
            return;

        hull.Comp.NightVision = enabled;
        var outside = TryComp<EyeComponent>(hull.Comp.Driver, out var eye) && eye.Target == hull.Owner;
        _nightVision.SetEnabled(hull.Comp.DriverSeat, enabled && outside, hull.Comp.Driver);
    }

    private void SetEngine(Entity<ArmoredVehicleComponent> hull, bool enabled)
    {
        if (!TryComp<ArmoredHullComponent>(hull, out var engine) || engine.EngineRunning == enabled)
            return;

        if (enabled && (Fuel(hull) <= 0 || !CanBreathe(hull, hull.Comp.IdleBurn * hull.Comp.OxygenPerUnit)))
        {
            PlayCabin(hull, hull.Comp.DeniedSound);
            return;
        }

        engine.EngineRunning = enabled;
        SetMotorAudio(hull, enabled);
        Dirty(hull, engine);
        _speed.RefreshMovementSpeedModifiers(hull);
        SetTelecom(hull, enabled && hull.Comp.Telecom);
        if (TryComp<PowerSupplierComponent>(hull.Comp.Plant, out var generator))
            generator.Enabled = enabled;
        hull.Comp.Draw = enabled && hull.Comp.Telecom ? hull.Comp.TelecomDraw : 0;
        hull.Comp.Burn = enabled ? BurnRate(hull.Comp) : 0;
        if (!enabled)
        {
            hull.Comp.TankFeed = false;
            SetHeadlights(hull, false);
            SetNightVision(hull, false);
        }
    }

    private void SetTelecom(Entity<ArmoredVehicleComponent> hull, bool enabled)
    {
        if (enabled)
        {
            EnsureComp<TelecomServerComponent>(hull);
            EnsureComp<TelecomServerComponent>(hull.Comp.Plant);
        }
        else
        {
            RemComp<TelecomServerComponent>(hull);
            RemComp<TelecomServerComponent>(hull.Comp.Plant);
        }
    }

    private void OnOutside(Entity<ArmoredVehicleComponent> hull, ref ListenEvent args)
    {
        if (hull.Comp.Line && Exists(hull.Comp.Plant))
            RelayVoice(hull, hull.Comp.Plant, args);
    }

    private void OnInside(Entity<VehiclePlantComponent> plant, ref ListenEvent args)
    {
        if (TryHull(plant, out var hull) && hull.Comp.Line)
            RelayVoice(plant, hull, args);
    }

    private void RelayVoice(EntityUid microphone, EntityUid speaker, ListenEvent args)
    {
        if (!HasComp<MindContainerComponent>(args.Source) || !_interaction.InRangeUnobstructed(args.Source, microphone, 0))
            return;
        _chat.TrySendInGameICMessage(speaker, args.Message, InGameICChatType.Speak, ChatTransmitRange.GhostRangeLimit,
            nameOverride: Loc.GetString("armored-vehicle-phone"), checkRadioPrefix: false, languageOverride: _language.GetLanguage(args.Source));
    }

    private float Fuel(EntityUid hull) => _solutions.GetTotalPrototypeQuantity(hull, "WeldingFuel").Float();

    private GasMixture? Reserve(EntityUid hull)
    {
        return TryComp<GasTankComponent>(_slots.GetItemOrNull(hull, "oxygen"), out var tank) ? tank.Air : null;
    }

    private bool CanBreathe(Entity<ArmoredVehicleComponent> hull, float needed)
    {
        var gas = _atmos.GetTileMixture(hull.Owner);
        var oxygen = gas?.GetMoles(Gas.Oxygen) ?? 0;
        hull.Comp.TankFeed = gas == null || oxygen < needed || oxygen * gas.Pressure < hull.Comp.MinimumOxygenPressure * gas.TotalMoles;
        return !hull.Comp.TankFeed || Reserve(hull)?.GetMoles(Gas.Oxygen) >= needed;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<ArmoredVehicleComponent, ArmoredHullComponent>();
        while (query.MoveNext(out var uid, out var vehicle, out var engine))
        {
            if (vehicle.Interior is not { } map || vehicle.NextUpdate > now || TerminatingOrDeleted(map))
                continue;
            if (!vehicle.AirInitialized)
            {
                if (!InitializeAir(map, vehicle.Air))
                    continue;
                vehicle.AirInitialized = true;
            }
            vehicle.NextUpdate = TimeSpan.FromSeconds(1) + (vehicle.NextUpdate == default ? now : vehicle.NextUpdate);
            CheckCabinFire((uid, vehicle), map);
            if (EntityManager.IsQueuedForDeletion(uid))
                continue;
            if (engine.EngineRunning && !RunPlant((uid, vehicle), map))
                SetEngine((uid, vehicle), false);
            if (vehicle.Driver != null)
                UpdateDisplay((uid, vehicle));
        }
    }

    private bool InitializeAir(EntityUid map, GasMixture air)
    {
        for (var x = 0; x < 4; x++)
        for (var y = 0; y < 2; y++)
        {
            var tile = _atmos.GetTileMixture(map, map, new Vector2i(x, y), true);
            if (tile == null || tile.Immutable)
                return false;
            tile.CopyFrom(air);
        }
        return true;
    }

    private static float BurnRate(ArmoredVehicleComponent v)
    {
        return v.IdleBurn + (v.FullBurn - v.IdleBurn) * v.Draw / v.Output;
    }

    private bool RunPlant(Entity<ArmoredVehicleComponent> hull, EntityUid map)
    {
        var v = hull.Comp;
        if (!TryComp<PowerSupplierComponent>(v.Plant, out var generator) ||
            !_solutions.TryGetSolution(hull.Owner, "tank", out var tank, out var fuel))
            return false;

        var ambient = _atmos.GetTileMixture(hull.Owner, true);
        var cabin = _atmos.GetTileMixture(v.Plant);
        var delta = v.Target + Atmospherics.T0C - (cabin?.Temperature ?? Atmospherics.T20C);
        var regulate = v.Climate && MathF.Abs(delta) >= 0.5f;
        var internalDraw = (regulate ? v.ClimateDraw : 0) + (v.Telecom ? v.TelecomDraw : 0) +
                           (v.Headlights ? v.HeadlightDraw : 0) + (v.NightVision ? v.NightVisionDraw : 0);
        generator.MaxSupply = Math.Max(0, v.Output - internalDraw);
        v.Draw = Math.Clamp((int) generator.CurrentSupply + internalDraw, 0, v.Output);
        v.Burn = BurnRate(v);
        var oxygen = v.Burn * v.OxygenPerUnit;
        var required = v.Burn + v.FuelRemainder;
        FixedPoint2 units = required;
        if (fuel.GetTotalPrototypeQuantity("WeldingFuel") < units || !CanBreathe(hull, oxygen))
            return false;
        v.FuelRemainder = required - units.Float();
        _solutions.RemoveReagent(tank.Value, "WeldingFuel", units);
        var feed = v.TankFeed ? Reserve(hull) : ambient;
        if (feed is { Immutable: false })
            feed.AdjustMoles(Gas.Oxygen, -oxygen);
        if (ambient is { Immutable: false })
            ambient.AdjustMoles(Gas.CarbonDioxide, oxygen);

        if (!v.Climate && v.AirMode == VehicleAirMode.Recirculate)
            return true;
        var vent = v.AirMode == VehicleAirMode.Vent;
        var filtered = v.AirMode == VehicleAirMode.Filter;
        for (var x = 0; x < 4; x++)
        for (var y = 0; y < 2; y++)
        {
            var index = new Vector2i(x, y);
            if (_atmos.GetTileMixture(map, map, index, regulate || vent) is not { Immutable: false } tile)
                continue;
            if (vent && ambient != null)
            {
                var exhaust = tile.RemoveRatio(v.ExchangeFraction);
                var intake = ambient.RemoveRatio(v.ExchangeFraction);
                if (!ambient.Immutable)
                    _atmos.Merge(ambient, exhaust);
                _atmos.Merge(tile, intake);
            }
            if (regulate)
                tile.Temperature += Math.Clamp(v.Target + Atmospherics.T0C - tile.Temperature, -v.ClimateRate, v.ClimateRate);

            var changed = (v.Climate || filtered) && Purge(tile, ambient, v.ScrubRate);
            if (filtered && ambient != null)
            {
                var target = Atmospherics.OneAtmosphere * tile.Volume / (Atmospherics.R * tile.Temperature);
                changed |= BalanceGas(tile, ambient, Gas.Oxygen, target * Atmospherics.OxygenStandard, v.ExchangeFraction);
                changed |= BalanceGas(tile, ambient, Gas.Nitrogen, target * Atmospherics.NitrogenStandard, v.ExchangeFraction);
            }
            if (changed && !regulate && !vent)
                _atmos.GetTileMixture(map, map, index, true);
        }
        return true;
    }

    private bool BalanceGas(GasMixture cabin, GasMixture outside, Gas gas, float target, float fraction)
    {
        var delta = target - cabin.GetMoles(gas);
        var source = delta > 0 ? outside : cabin;
        var destination = delta > 0 ? cabin : outside;
        var amount = MathF.Min(MathF.Abs(delta), MathF.Min(source.GetMoles(gas), target * fraction));
        if (amount <= Atmospherics.GasMinMoles)
            return false;

        source.AdjustMoles(gas, -amount);
        _airSample.Clear();
        _airSample.Temperature = source.Temperature;
        _airSample.SetMoles(gas, amount);
        _atmos.Merge(destination, _airSample);
        return true;
    }

    private static bool Purge(GasMixture air, GasMixture? outside, float rate)
    {
        var changed = false;
        foreach (var gas in GasVentScrubberData.DefaultFilterGases)
        {
            var amount = MathF.Min(air.GetMoles(gas), rate);
            if (amount <= 0)
                continue;

            air.AdjustMoles(gas, -amount);
            outside?.AdjustMoles(gas, amount);
            changed = true;
        }
        return changed;
    }

    private static byte[] Composition(GasMixture? air, byte[]? previous)
    {
        if (air == null || air.TotalMoles <= 0)
            return [];
        Span<byte> result = stackalloc byte[Atmospherics.TotalNumberOfGases];
        var scale = 100f / air.TotalMoles;
        for (var i = 0; i < result.Length; i++)
            result[i] = (byte) MathF.Round(air.GetMoles(i) * scale);
        return previous != null && result.SequenceEqual(previous) ? previous : result.ToArray();
    }

    private void UpdateDisplay(Entity<ArmoredVehicleComponent> hull)
    {
        var v = hull.Comp;
        if (v.Driver is not { } driver || !_ui.IsUiOpen(v.DriverSeat, VehicleUiKey.Display, driver) ||
            !TryComp<ArmoredHullComponent>(hull, out var engine) || !TryComp<DamageableComponent>(hull, out var body) ||
            !_solutions.TryGetSolution(hull.Owner, "tank", out _, out var fuel))
            return;

        var inside = _atmos.GetTileMixture(v.Plant);
        var outside = _atmos.GetTileMixture(hull.Owner);
        var units = Fuel(hull);
        var limit = _destructible.DestroyedAt(hull).Float();
        _ui.TryGetUiState<VehicleDisplayState>(v.DriverSeat, VehicleUiKey.Display, out var last);
        var readings = new VehicleReadings
        {
            Running = engine.EngineRunning,
            Headlights = v.Headlights,
            NightVision = v.NightVision,
            CabinFire = v.Smoke != null,
            HatchLocked = v.HatchLocked,
            RampLocked = v.RampLocked,
            AirMode = v.AirMode,
            Climate = v.Climate,
            Telecom = v.Telecom,
            Line = v.Line,
            Chart = _ops.CanUseVehicleMap(hull.Owner, driver),
            Target = v.Target,
            Load = (int) MathF.Ceiling(Payload(v)),
            Capacity = v.Capacity,
            Supply = v.Output,
            Draw = v.Draw,
            Fuel = (int) MathF.Ceiling(units),
            TankSize = (int) fuel.MaxVolume.Float(),
            Minutes = v.Burn > 0 ? (int) MathF.Ceiling(units / v.Burn / 60) : 0,
            Oxygen = (int) (Reserve(hull)?.Pressure ?? 0),
            TankFeed = v.TankFeed,
            Integrity = limit > 0 ? (int) Math.Clamp(100 - 100 * body.TotalDamage.Float() / limit, 0, 100) : 0,
            InsideTemperature = (int) MathF.Round((inside?.Temperature ?? 0) - Atmospherics.T0C),
            OutsideTemperature = (int) MathF.Round((outside?.Temperature ?? 0) - Atmospherics.T0C),
            InsidePressure = MathF.Round(inside?.Pressure ?? 0, 1),
            OutsidePressure = MathF.Round(outside?.Pressure ?? 0, 1),
            InsideGases = Composition(inside, last?.Readings.InsideGases),
            OutsideGases = Composition(outside, last?.Readings.OutsideGases),
        };
        if (last?.Readings != readings)
            _ui.SetUiState(v.DriverSeat, VehicleUiKey.Display, new VehicleDisplayState(readings));
    }
}
