using Content.Shared.Atmos;
using Robust.Shared.Audio;

namespace Content.Server._Mono.Power;

[RegisterComponent]
public sealed partial class PlasmaTurbineComponent : Component
{
    /// <summary>Spawn with the rotor already at the governor setpoint.</summary>
    [DataField] public bool StartOnMapInit;

    /// <summary>Onboard plasma for running without a pressurized inlet.</summary>
    [DataField] public GasMixture? Reserve;

    /// <summary>The inlet pipe node.</summary>
    [DataField(required: true)] public string Inlet = string.Empty;

    /// <summary>Minimum selectable speed, in RPM.</summary>
    [DataField(required: true)] public int MinRpm;

    /// <summary>Maximum selectable speed, in RPM.</summary>
    [DataField(required: true)] public int MaxRpm;

    /// <summary>Governor setpoint, in RPM.</summary>
    [DataField(required: true)] public int TargetRpm;

    /// <summary>Maximum acceleration in RPM per second.</summary>
    [DataField(required: true)] public float RpmRamp;

    /// <summary>Rotor rundown rate in RPM per second.</summary>
    [DataField(required: true)] public float RpmDecay;

    /// <summary>Rotor speed lost to a sudden full load before the governor compensates.</summary>
    [DataField(required: true)] public float LoadDroopRpm;

    /// <summary>Time constant in seconds for the governor to compensate for changes in load.</summary>
    [DataField(required: true)] public float GovernorResponse;

    /// <summary>Fraction of full-load fuel needed to hold the same speed unloaded.</summary>
    [DataField(required: true)] public float UnloadedFuelFraction;

    /// <summary>Available electrical output at maximum speed, in watts.</summary>
    [DataField(required: true)] public float MaxPower;

    /// <summary>Plasma consumed per second at maximum speed.</summary>
    [DataField(required: true)] public float FullSpeedFuelRate;

    /// <summary>Plasma partial pressure in kPa below which the turbine shuts down.</summary>
    [DataField(required: true)] public float CutoffPressure;

    /// <summary>Plasma partial pressure in kPa needed to reach maximum speed.</summary>
    [DataField(required: true)] public float FullSpeedPressure;

    /// <summary>Rotor speed at which the shutdown sound starts during rundown.</summary>
    [DataField(required: true)] public float ShutdownCueRpm;

    [DataField] public SoundSpecifier? StartSound;
    [DataField] public SoundSpecifier? StopSound;

    public EntityUid? Transition;
    public bool Operating;
    public float Rpm;
    public float CompensatedLoad;
    public byte RotorPercent;
}
