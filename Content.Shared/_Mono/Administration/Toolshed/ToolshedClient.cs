using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Administration.Toolshed;

[RegisterComponent, NetworkedComponent]
public sealed partial class ToolshedInventorySlotsComponent : Component;

[Serializable, NetSerializable]
public sealed class RefreshInputEvent(NetEntity target) : EntityEventArgs
{
    public NetEntity Target = target;
}

[Serializable, NetSerializable]
public sealed class InspectEntityEvent(NetEntity target) : EntityEventArgs
{
    public NetEntity Target = target;
}
