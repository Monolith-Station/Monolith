using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Maintenance;

[Serializable, NetSerializable]
public enum MachineMaintenanceUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public enum MaintenanceResult : byte
{
    Ready,
    Hit,
    Early,
    Late,
}

[Serializable, NetSerializable]
public readonly record struct MaintenanceSweep(
    TimeSpan Start,
    double Phase,
    float Duration,
    TimeSpan ResponseTimeout)
{
    public double PhaseAt(TimeSpan time)
        => (Phase + Math.Max(0, (time - Start).TotalSeconds) / Duration) % 2;

    public float Cursor(TimeSpan time, out bool movingLeft)
    {
        var phase = PhaseAt(time);
        movingLeft = phase >= 1;
        return (float) (1 - Math.Abs(1 - phase));
    }

    public MaintenanceResult Evaluate(TimeSpan time, float fill)
    {
        if (Cursor(time, out var movingLeft) <= fill)
            return MaintenanceResult.Hit;

        return movingLeft ? MaintenanceResult.Early : MaintenanceResult.Late;
    }
}

[Serializable, NetSerializable]
public sealed class MachineMaintenanceOpenState(uint revision) : BoundUserInterfaceState
{
    public uint Revision = revision;
}

[Serializable, NetSerializable]
public sealed class MachineMaintenanceReadyMessage(uint revision) : BoundUserInterfaceMessage
{
    public uint Revision = revision;
}

[Serializable, NetSerializable]
public sealed class MachineMaintenanceState : BoundUserInterfaceMessage
{
    public uint Revision;
    public int Condition;
    public int MinutesLeft;
    public bool Offline;
    public float Fill;
    public MaintenanceSweep? Sweep;
    public MaintenanceResult Result;
}

[Serializable, NetSerializable]
public sealed class MachineMaintenancePressMessage : BoundUserInterfaceMessage
{
    public uint Revision;
    public TimeSpan Sample;
}
