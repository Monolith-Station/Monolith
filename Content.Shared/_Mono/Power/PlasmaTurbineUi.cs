using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Power;

[Serializable, NetSerializable]
public enum PlasmaTurbineUiKey : byte
{
    Key
}

[Serializable, NetSerializable]
public enum PlasmaTurbineVisuals : byte
{
    Running,
    RotorPercent
}

[Serializable, NetSerializable]
public readonly record struct PlasmaTurbineReadout(bool Running, int Rpm, int TargetRpm, int MinRpm, int MaxRpm,
    int FuelPressure, bool FuelReady, bool OnReserve, bool PressureLimited, int DeliveredKw, int AvailableKw);

[Serializable, NetSerializable]
public sealed class PlasmaTurbineUiState(PlasmaTurbineReadout readout) : BoundUserInterfaceState
{
    public PlasmaTurbineReadout Readout { get; } = readout;
}

[Serializable, NetSerializable]
public sealed class PlasmaTurbineSetRunningMessage(bool running) : BoundUserInterfaceMessage
{
    public bool Running { get; } = running;
}

[Serializable, NetSerializable]
public sealed class PlasmaTurbineSetRpmMessage(int rpm) : BoundUserInterfaceMessage
{
    public int Rpm { get; } = rpm;
}
