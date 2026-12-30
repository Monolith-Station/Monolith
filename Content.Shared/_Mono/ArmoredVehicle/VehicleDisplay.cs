using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ArmoredVehicle;

[Serializable, NetSerializable]
public enum VehicleUiKey : byte
{
    Display,
}

[Serializable, NetSerializable]
public enum VehicleAirMode : byte
{
    Recirculate,
    Filter,
    Vent,
}

[Serializable, NetSerializable]
public enum VehicleControl : byte
{
    Engine,
    Headlights,
    NightVision,
    HatchLock,
    RampLock,
    Exchange,
    Heater,
    Cooler,
    Climate,
    Telecom,
    Line,
    Map,
}

[Serializable, NetSerializable]
public sealed class VehicleControlMessage(VehicleControl control) : BoundUserInterfaceMessage
{
    public VehicleControl Control = control;
}

[Serializable, NetSerializable]
public sealed class VehicleDisplayState(VehicleReadings readings) : BoundUserInterfaceState
{
    public VehicleReadings Readings = readings;
}

[Serializable, NetSerializable]
public record struct VehicleReadings()
{
    public bool Running;
    public bool Headlights;
    public bool NightVision;
    public bool CabinFire;
    public bool Telecom;
    public bool Line;
    public bool HatchLocked;
    public bool RampLocked;
    public VehicleAirMode AirMode;
    public bool Climate;
    public bool TankFeed;
    public bool Chart;
    public int Target;
    public int Load;
    public int Capacity;
    public int Supply;
    public int Draw;
    public int Fuel;
    public int TankSize;
    public int Minutes;
    public int Oxygen;
    public int Integrity;
    public int InsideTemperature;
    public int OutsideTemperature;
    public float InsidePressure;
    public float OutsidePressure;
    public byte[] InsideGases = [];
    public byte[] OutsideGases = [];
}
