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
    float Target,
    float Duration,
    bool Reverse,
    int Hits,
    int Required,
    MaintenanceResult Result)
{
    public float HalfWidth => 0.085f - Hits * 0.006f;

    public float Cursor(TimeSpan time, out bool movingLeft)
    {
        var phase = (float) (Math.Max(0, (time - Start).TotalSeconds) / Duration % 2);
        movingLeft = Reverse ^ (phase >= 1);
        var travel = 1f - Math.Abs(1f - phase);
        var position = travel + 0.22f * travel * (1f - travel) * (2f * travel - 1f);
        return Reverse ? 1f - position : position;
    }

    public MaintenanceResult Evaluate(TimeSpan time)
    {
        var offset = Cursor(time, out var movingLeft) - Target;
        if (Math.Abs(offset) <= HalfWidth)
            return MaintenanceResult.Hit;

        return (offset < 0) ^ movingLeft ? MaintenanceResult.Early : MaintenanceResult.Late;
    }
}

[Serializable, NetSerializable]
public sealed class MachineMaintenanceState : BoundUserInterfaceState
{
    public int Condition;
    public int MinutesLeft;
    public bool HasWrench;
    public MaintenanceSweep? Sweep;
    public float? Stop;
}

[Serializable, NetSerializable]
public sealed class MachineMaintenancePressMessage : BoundUserInterfaceMessage
{
    public TimeSpan Start;
}
