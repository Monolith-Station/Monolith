using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mono.Sector.Components;

[Serializable, NetSerializable]
public enum StrategicIoVisuals : byte
{
    Running,
}

[RegisterComponent]
public sealed partial class StrategicIoMachineComponent : Component
{
    [DataField]
    public Dictionary<StrategicResource, int> Inputs = new();

    [DataField]
    public Dictionary<StrategicResource, int> Outputs = new();

    [DataField]
    public float Interval = 60f;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    public TimeSpan NextTick;

    [DataField]
    public bool RequirePower = true;
}
