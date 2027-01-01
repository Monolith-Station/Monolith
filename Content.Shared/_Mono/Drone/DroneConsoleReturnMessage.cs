using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Drone;

[Serializable, NetSerializable]
public sealed class DroneConsoleReturnMessage(HashSet<NetEntity> selectedDrones) : BoundUserInterfaceMessage
{
    public HashSet<NetEntity> SelectedDrones = selectedDrones;
}
