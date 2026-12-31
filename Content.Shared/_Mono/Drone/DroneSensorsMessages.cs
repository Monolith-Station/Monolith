using Content.Shared._Mono.Sensors;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Drone;

[Serializable, NetSerializable]
public sealed class DroneSensorsRequest(NetEntity drone) : BoundUserInterfaceMessage
{
    public NetEntity Drone = drone;
}

[Serializable, NetSerializable]
public sealed class DroneSensorsSnapshot(NetEntity drone, SensorsBuiState? sensors) : BoundUserInterfaceMessage
{
    public NetEntity Drone = drone;
    public SensorsBuiState? Sensors = sensors;
}

[Serializable, NetSerializable]
public sealed class DroneSensorsSetEmcon(NetEntity drone, NetEntity sensor, bool? enabled, bool? activeMode) : BoundUserInterfaceMessage
{
    public NetEntity Drone = drone;
    public NetEntity Sensor = sensor;
    public bool? Enabled = enabled;
    public bool? ActiveMode = activeMode;
}

[Serializable, NetSerializable]
public sealed class DroneSensorsSetArc(NetEntity drone, NetEntity sensor, float arcOffsetDegrees) : BoundUserInterfaceMessage
{
    public NetEntity Drone = drone;
    public NetEntity Sensor = sensor;
    public float ArcOffsetDegrees = arcOffsetDegrees;
}

[Serializable, NetSerializable]
public sealed class DroneSensorsSetDatalink(NetEntity drone, List<string> codes, bool all = false) : BoundUserInterfaceMessage
{
    public NetEntity Drone = drone;
    public List<string> Codes = codes;
    public bool All = all;
}
