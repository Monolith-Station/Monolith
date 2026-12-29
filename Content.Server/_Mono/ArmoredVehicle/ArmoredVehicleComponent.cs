using System.Numerics;
using Content.Shared.Atmos;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.ArmoredVehicle;

[RegisterComponent]
public sealed partial class ArmoredVehicleComponent : Component
{
    [DataField(required: true)] public EntProtoId Cabin;
    [DataField(required: true)] public EntProtoId Seat;
    [DataField(required: true)] public EntProtoId Hatch;
    [DataField(required: true)] public EntProtoId Ramp;
    [DataField(required: true)] public EntProtoId Periscope;
    [DataField(required: true)] public EntProtoId PassengerSeat;
    [DataField(required: true)] public GasMixture Air = default!;
    [DataField(required: true)] public string Floor = default!;
    [DataField(required: true)] public Vector2 HatchOffset;
    [DataField(required: true)] public Vector2 RampOffset;
    [DataField(required: true)] public TimeSpan ClimbTime;
    [DataField(required: true)] public float DriverZoom;
    [DataField(required: true)] public float PeriscopeZoom;

    public EntityUid? Interior;
    public EntityUid DriverSeat;
    public bool HatchLocked;
    public bool RampLocked;
}

[RegisterComponent]
public sealed partial class VehicleCabinComponent : Component
{
    public EntityUid Hull;
}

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
    public Vector2 MaxZoom;
    public Vector2 Zoom;
}
