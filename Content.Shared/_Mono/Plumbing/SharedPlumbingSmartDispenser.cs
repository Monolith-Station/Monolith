using Content.Shared.Chemistry;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Plumbing;

[Serializable, NetSerializable]
public enum PlumbingSmartDispenserUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class PlumbingSmartDispenserState(Dictionary<string, FixedPoint2> contents, FixedPoint2 limit) : BoundUserInterfaceState
{
    public Dictionary<string, FixedPoint2> Contents = contents;
    public FixedPoint2 Limit = limit;
}

[Serializable, NetSerializable]
public sealed class PlumbingContainerMessage(ContainerInfo? container, uint bindingId, uint revision) : BoundUserInterfaceMessage
{
    public ContainerInfo? Container = container;
    public uint BindingId = bindingId;
    public uint Revision = revision;
}

[Serializable, NetSerializable]
public sealed class PlumbingDispenseMessage(string reagent, ReagentDispenserDispenseAmount amount, uint bindingId) : BoundUserInterfaceMessage
{
    public string Reagent = reagent;
    public ReagentDispenserDispenseAmount Amount = amount;
    public uint BindingId = bindingId;
}

[Serializable, NetSerializable]
public sealed class PlumbingClearMessage(uint revision) : BoundUserInterfaceMessage
{
    public uint Revision = revision;
}

[Serializable, NetSerializable]
public sealed class PlumbingRequestContainerMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class PlumbingToggleValveMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed partial class PlumbingPatchDoAfterEvent : SimpleDoAfterEvent;
