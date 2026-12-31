using Content.Server.Atmos.Piping.Components;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Content.Shared._Mono.Power;
using Content.Shared.Atmos;
using Robust.Server.Audio;

namespace Content.Server._Mono.Power;

public sealed partial class PlasmaTurbineSystem : EntitySystem
{
    [Dependency] private NodeContainerSystem _nodes = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<PlasmaTurbineComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PlasmaTurbineComponent, AtmosDeviceUpdateEvent>(OnAtmosUpdate);
        SubscribeLocalEvent<PlasmaTurbineComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<PlasmaTurbineComponent, BoundUIOpenedEvent>(OnUiOpened);
        SubscribeLocalEvent<PlasmaTurbineComponent, PlasmaTurbineSetRunningMessage>(OnSetRunning);
        SubscribeLocalEvent<PlasmaTurbineComponent, PlasmaTurbineSetRpmMessage>(OnSetRpm);
    }

    private void OnMapInit(Entity<PlasmaTurbineComponent> ent, ref MapInitEvent args)
    {
        var comp = ent.Comp;
        if (!comp.StartOnMapInit || !TryComp<PowerSupplierComponent>(ent, out var supplier))
            return;

        var pressure = GetFuelPressure(GetInlet(ent));
        if (pressure < comp.CutoffPressure)
            return;

        comp.Rpm = Math.Min(comp.TargetRpm, comp.MaxRpm * Math.Min(pressure / comp.FullSpeedPressure, 1f));
        SetRunning(ent, supplier, true);
        supplier.MaxSupply = comp.MaxPower * comp.Rpm / comp.MaxRpm;
        UpdateRotor(ent);
    }

    private void OnAtmosUpdate(Entity<PlasmaTurbineComponent> ent, ref AtmosDeviceUpdateEvent args)
    {
        var comp = ent.Comp;
        if (!comp.Operating && comp.Rpm <= 0 && !_ui.IsUiOpen(ent.Owner, PlasmaTurbineUiKey.Key))
            return;

        var air = GetInlet(ent);
        if (comp.Operating && TryComp<PowerSupplierComponent>(ent, out var supplier))
        {
            var pressure = GetFuelPressure(air);
            if (air == null || pressure < comp.CutoffPressure)
                SetRunning(ent, supplier, false);
            else
                RunGovernor(comp, supplier, air, pressure, args.dt);
        }

        if (!comp.Operating)
        {
            var previous = comp.Rpm;
            comp.Rpm = Math.Max(0, previous - comp.RpmDecay * args.dt);
            if (previous > comp.ShutdownCueRpm && comp.Rpm <= comp.ShutdownCueRpm)
                comp.Transition = _audio.PlayPvs(comp.StopSound, ent.Owner)?.Entity;
        }

        UpdateRotor(ent);
        UpdateUi(ent, air);
    }

    private static void RunGovernor(PlasmaTurbineComponent comp, PowerSupplierComponent supplier,
        GasMixture air, float pressure, float dt)
    {
        var load = Math.Clamp(supplier.CurrentSupply / comp.MaxPower, 0f, 1f);
        var correction = (comp.CompensatedLoad - load) * comp.LoadDroopRpm;
        comp.CompensatedLoad += (load - comp.CompensatedLoad) * (1 - MathF.Exp(-dt / comp.GovernorResponse));

        var limit = comp.MaxRpm * Math.Min(pressure / comp.FullSpeedPressure, 1f);
        var target = Math.Clamp(comp.TargetRpm + correction, 0f, limit);
        comp.Rpm += Math.Clamp(target - comp.Rpm, -comp.RpmDecay * dt, comp.RpmRamp * dt);

        var speed = comp.Rpm / comp.MaxRpm;
        var burn = speed * comp.UnloadedFuelFraction + Math.Min(speed, load) * (1 - comp.UnloadedFuelFraction);
        var requested = comp.FullSpeedFuelRate * burn * dt;
        var fuel = Math.Min(air.GetMoles(Gas.Plasma), requested);
        air.AdjustMoles(Gas.Plasma, -fuel);
        supplier.MaxSupply = requested > 0 ? comp.MaxPower * speed * (fuel / requested) : 0;
    }

    private void UpdateRotor(Entity<PlasmaTurbineComponent> ent)
    {
        var comp = ent.Comp;
        var percent = (byte) MathF.Ceiling(100f * comp.Rpm / comp.MaxRpm);
        if (percent == comp.RotorPercent)
            return;

        if (percent == 0 || comp.RotorPercent == 0)
            _appearance.SetData(ent, PlasmaTurbineVisuals.Running, percent > 0);

        comp.RotorPercent = percent;
        _appearance.SetData(ent, PlasmaTurbineVisuals.RotorPercent, percent);
    }

    private void OnAnchorChanged(Entity<PlasmaTurbineComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!Transform(ent).Anchored && TryComp<PowerSupplierComponent>(ent, out var supplier))
        {
            SetRunning(ent, supplier, false);
            ent.Comp.Rpm = 0;
            UpdateRotor(ent);
        }

        UpdateUi(ent, GetInlet(ent));
    }

    private void OnUiOpened(Entity<PlasmaTurbineComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent, GetInlet(ent));
    }

    private void OnSetRunning(Entity<PlasmaTurbineComponent> ent, ref PlasmaTurbineSetRunningMessage args)
    {
        if (!TryComp<PowerSupplierComponent>(ent, out var supplier))
            return;

        var air = GetInlet(ent);
        if (!args.Running || GetFuelPressure(air) >= ent.Comp.CutoffPressure)
            SetRunning(ent, supplier, args.Running);

        UpdateUi(ent, air);
    }

    private void OnSetRpm(Entity<PlasmaTurbineComponent> ent, ref PlasmaTurbineSetRpmMessage args)
    {
        ent.Comp.TargetRpm = Math.Clamp(args.Rpm, ent.Comp.MinRpm, ent.Comp.MaxRpm);
        UpdateUi(ent, GetInlet(ent));
    }

    private void SetRunning(Entity<PlasmaTurbineComponent> ent, PowerSupplierComponent supplier, bool running)
    {
        if (ent.Comp.Operating == running)
            return;

        ent.Comp.Operating = running;
        ent.Comp.CompensatedLoad = 0;
        supplier.MaxSupply = 0;
        supplier.Enabled = running;
        ent.Comp.Transition = _audio.Stop(ent.Comp.Transition);
        if (ent.Comp.Rpm <= ent.Comp.ShutdownCueRpm)
            ent.Comp.Transition = _audio.PlayPvs(running ? ent.Comp.StartSound : ent.Comp.StopSound, ent.Owner)?.Entity;
    }

    private GasMixture? GetInlet(Entity<PlasmaTurbineComponent> ent)
    {
        if (!Transform(ent).Anchored)
            return null;

        var air = _nodes.TryGetNode(ent.Owner, ent.Comp.Inlet, out PipeNode? inlet) && inlet.NodeGroup != null
            ? inlet.Air
            : null;
        if (ent.Comp.Reserve is { } reserve && GetFuelPressure(air) < ent.Comp.CutoffPressure &&
            GetFuelPressure(reserve) >= ent.Comp.CutoffPressure)
            return reserve;

        return air;
    }

    private static float GetFuelPressure(GasMixture? air)
    {
        if (air == null || air.Volume <= 0)
            return 0;

        return air.GetMoles(Gas.Plasma) * Atmospherics.R * air.Temperature / air.Volume;
    }

    private void UpdateUi(Entity<PlasmaTurbineComponent> ent, GasMixture? air)
    {
        var key = PlasmaTurbineUiKey.Key;
        if (!_ui.IsUiOpen(ent.Owner, key))
            return;

        TryComp<PowerSupplierComponent>(ent, out var supplier);
        var kw = supplier?.MaxSupply ?? 0f;
        var delivered = Math.Min(kw, supplier?.CurrentSupply ?? 0f);
        var comp = ent.Comp;
        var pressure = GetFuelPressure(air);
        var readout = new PlasmaTurbineReadout(comp.Operating, (int) MathF.Round(comp.Rpm), comp.TargetRpm,
            comp.MinRpm, comp.MaxRpm, (int) MathF.Round(pressure), pressure >= comp.CutoffPressure,
            air != null && air == comp.Reserve, comp.Operating && pressure * comp.MaxRpm < comp.FullSpeedPressure * comp.TargetRpm,
            (int) MathF.Round(delivered / 1000f), (int) MathF.Round(kw / 1000f));

        if (!_ui.TryGetUiState<PlasmaTurbineUiState>(ent.Owner, key, out var last) || last.Readout != readout)
            _ui.SetUiState(ent.Owner, key, new PlasmaTurbineUiState(readout));
    }
}
