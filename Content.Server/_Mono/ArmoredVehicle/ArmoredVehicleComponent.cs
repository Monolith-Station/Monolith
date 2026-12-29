using System.Numerics;
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Atmos;
using Content.Shared.Damage;
using Robust.Shared.Audio;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.ArmoredVehicle;

[RegisterComponent]
public sealed partial class ArmoredVehicleComponent : Component
{
    [DataField(required: true)] public EntProtoId Cabin;
    [DataField(required: true)] public Color CabinLight;
    [DataField(required: true)] public EntProtoId<VehicleWreckComponent> Wreck;
    [DataField(required: true)] public EntProtoId Engine;
    [DataField(required: true)] public EntProtoId Seat;
    [DataField(required: true)] public EntProtoId Hatch;
    [DataField(required: true)] public EntProtoId Ramp;
    [DataField(required: true)] public EntProtoId Periscope;
    [DataField(required: true)] public EntProtoId ExtinguisherRack;
    [DataField(required: true)] public EntProtoId CabinViewAction;
    [DataField(required: true)] public EntProtoId DisplayAction;
    [DataField(required: true)] public EntProtoId FireSmoke;
    [DataField(required: true)] public Vector2 SmokeOffset;
    [DataField(required: true)] public EntProtoId[] PassengerSeats = [];
    [DataField(required: true)] public GasMixture Air = default!;
    [DataField(required: true)] public string Floor = default!;
    [DataField(required: true)] public Vector2 HatchOffset;
    [DataField(required: true)] public Vector2 RampOffset;
    [DataField(required: true)] public TimeSpan ClimbTime;
    [DataField(required: true)] public float DriverZoom;
    [DataField(required: true)] public float PeriscopeZoom;

    [DataField(required: true)] public EntProtoId Lining;
    [DataField(required: true)] public EntProtoId Corner;
    [DataField(required: true)] public int Capacity;
    [DataField(required: true)] public int Output;
    [DataField(required: true)] public int ClimateDraw;
    [DataField(required: true)] public int TelecomDraw;
    [DataField(required: true)] public int HeadlightDraw;
    [DataField(required: true)] public int NightVisionDraw;
    [DataField(required: true)] public float PhoneRange;
    [DataField(required: true)] public float IdleBurn;
    [DataField(required: true)] public float FullBurn;
    [DataField(required: true)] public float OxygenPerUnit;
    [DataField(required: true)] public float MinimumOxygenPressure;
    [DataField(required: true)] public float ExchangeFraction;
    /// <summary>Moles removed per contaminant per cabin tile each second.</summary>
    [DataField(required: true)] public float ScrubRate;
    [DataField(required: true)] public float ClimateRate;
    [DataField(required: true)] public int Target;
    [DataField(required: true)] public int MinimumTarget;
    [DataField(required: true)] public int MaximumTarget;
    [DataField(required: true)] public int ImpactThreshold;
    [DataField(required: true)] public float PenetrationThreshold;
    [DataField(required: true)] public int MinimumPenetratingDamage;
    [DataField(required: true)] public float BlastPenetration;
    [DataField(required: true)] public float IgnitionChance;
    [DataField(required: true)] public float EngineFireChance;
    [DataField(required: true)] public float HeatPerFireStack;
    [DataField(required: true)] public float SpallFraction;
    [DataField(required: true)] public float PenetratingSpallFraction;
    [DataField(required: true)] public int FallDamage;
    [DataField(required: true)] public float FallMultiplier;
    [DataField(required: true)] public float MinimumRamSpeed;
    /// <summary>Blunt damage to the target per squared m/s of closing speed.</summary>
    [DataField(required: true)] public float RamDamage;
    /// <summary>Additional structural damage as a multiple of the ram's blunt damage.</summary>
    [DataField(required: true)] public float StructuralRamMultiplier;
    /// <summary>Fraction of approach speed retained after breaching a structure.</summary>
    [DataField(required: true)] public float BreachSpeedFraction;
    /// <summary>Hull damage per squared m/s against a solid obstacle, reduced for lighter bodies.</summary>
    [DataField(required: true)] public float CrashDamage;
    [DataField(required: true)] public TimeSpan RamKnockdown;

    [DataField(required: true)] public SoundSpecifier HatchSound = default!;
    [DataField(required: true)] public SoundSpecifier RampSound = default!;
    [DataField(required: true)] public SoundSpecifier LockSound = default!;
    [DataField(required: true)] public SoundSpecifier UnlockSound = default!;
    [DataField(required: true)] public SoundSpecifier DeniedSound = default!;
    [DataField(required: true)] public SoundSpecifier OpticsSound = default!;
    [DataField(required: true)] public SoundSpecifier VentSound = default!;
    [DataField(required: true)] public SoundSpecifier RelaySound = default!;
    [DataField(required: true)] public SoundSpecifier ConnectSound = default!;
    [DataField(required: true)] public SoundSpecifier DisconnectSound = default!;
    [DataField(required: true)] public SoundSpecifier FireAlarm = default!;
    [DataField(required: true)] public SoundSpecifier HitSound = default!;
    [DataField(required: true)] public SoundSpecifier PenetrationSound = default!;
    [DataField(required: true)] public TimeSpan HitSoundDelay;
    [DataField(required: true)] public SoundSpecifier CrashSound = default!;
    [DataField(required: true)] public TimeSpan CrashSoundDelay;
    [DataField(required: true)] public SoundSpecifier CabinBlastSound = default!;
    public TimeSpan NextHitSound;
    public TimeSpan NextCrashSound;

    public EntityUid? Interior;
    public EntityUid Shell;
    public EntityUid Plant;
    public EntityUid? Driver;
    public VehicleAirMode AirMode;
    public bool Climate = true;
    public bool Telecom = true;
    public bool Headlights;
    public bool NightVision;
    public bool Line;
    public bool TankFeed;
    public int Draw;
    public float Burn;
    public float FuelRemainder;
    public int LevelsFallen;
    public bool AirInitialized;
    public EntityUid? Smoke;
    public bool HotspotExposed;
    public TimeSpan NextUpdate;
    public EntityUid DriverSeat;
    public bool HatchLocked;
    public bool RampLocked;

    public bool CanPenetrate(float damage, float penetration)
    {
        return damage >= MinimumPenetratingDamage && penetration > PenetrationThreshold;
    }
}

[RegisterComponent]
public sealed partial class VehicleMotorAudioComponent : Component
{
    [DataField(required: true)] public SoundSpecifier StartSound = default!;
    [DataField(required: true)] public SoundSpecifier StopSound = default!;
    [DataField(required: true)] public SoundSpecifier IdleSound = default!;
    [DataField(required: true)] public SoundSpecifier DriveSound = default!;
    public EntityUid? Transition;
    public EntityUid? Stream;
}

[RegisterComponent]
public sealed partial class VehicleWreckComponent : Component
{
    [DataField(required: true)] public SoundSpecifier RescueSound = default!;
    /// <summary>Kept in the stripped cabin until extracted, outside the exterior's visibility set.</summary>
    public Container? Crew;
}

[RegisterComponent]
public sealed partial class VehicleWreckHoldComponent : Component
{
    public EntityUid Wreck;
}

[RegisterComponent]
public sealed partial class VehicleCabinComponent : Component
{
    public EntityUid Hull;
}

[RegisterComponent]
public sealed partial class VehicleLiningComponent : Component
{
    /// <summary>Share of a cabin blast transferred to the hull by this tile.</summary>
    [DataField(required: true)] public float BlastFraction;
    /// <summary>The same explosion can find a lining through both spatial and anchored lookups.</summary>
    public DamageSpecifier? LastBlast;
}

[RegisterComponent]
public sealed partial class VehiclePlantComponent : Component;

[RegisterComponent]
public sealed partial class VehicleExitComponent : Component
{
    [DataField] public bool Hatch;
}

[RegisterComponent]
public sealed partial class VehiclePeriscopeComponent : Component;

[RegisterComponent]
public sealed partial class VehicleViewerComponent : Component
{
    public EntityUid Hull;
    public bool Driving;
    public EntityUid? ViewAction;
    public EntityUid? DisplayAction;
    public bool ReopenDisplay;
    public Vector2 MaxZoom;
    public Vector2 Zoom;
}
