using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ArmoredVehicle;

[Serializable, NetSerializable]
public enum VehicleUiKey : byte
{
    Display,
}

[Serializable, NetSerializable]
public enum VehicleControl : byte
{
    Engine,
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
    public bool Telecom;
    public bool Line;
    public bool Exchange;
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
    public int InsidePressure;
    public int OutsidePressure;
    public byte[] InsideGases = [];
    public byte[] OutsideGases = [];
}
