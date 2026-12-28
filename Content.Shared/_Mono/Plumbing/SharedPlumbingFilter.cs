using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Plumbing;

[Serializable, NetSerializable]
public enum PlumbingFilterUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class PlumbingFilterBoundUserInterfaceState : BoundUserInterfaceState
{
    public HashSet<string> FilteredReagents { get; }

    public bool Enabled { get; }

    public PlumbingFilterBoundUserInterfaceState(HashSet<string> filteredReagents, bool enabled)
    {
        FilteredReagents = filteredReagents;
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingFilterToggleMessage : BoundUserInterfaceMessage
{
    public bool Enabled { get; }

    public PlumbingFilterToggleMessage(bool enabled)
    {
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingFilterAddReagentMessage : BoundUserInterfaceMessage
{
    public string ReagentId { get; }

    public PlumbingFilterAddReagentMessage(string reagentId)
    {
        ReagentId = reagentId;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingFilterRemoveReagentMessage : BoundUserInterfaceMessage
{
    public string ReagentId { get; }

    public PlumbingFilterRemoveReagentMessage(string reagentId)
    {
        ReagentId = reagentId;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingFilterClearMessage : BoundUserInterfaceMessage;
