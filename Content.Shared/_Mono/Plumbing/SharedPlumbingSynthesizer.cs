using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Plumbing;

[Serializable, NetSerializable]
public enum PlumbingSynthesizerUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class PlumbingSynthesizerBoundUserInterfaceState : BoundUserInterfaceState
{
    public Dictionary<string, float> GeneratableReagents { get; }

    public string? SelectedReagent { get; }

    public Dictionary<string, FixedPoint2> BufferContents { get; }

    public bool Enabled { get; }

    public float BatteryCharge { get; }

    public PlumbingSynthesizerBoundUserInterfaceState(
        Dictionary<string, float> generatableReagents,
        string? selectedReagent,
        Dictionary<string, FixedPoint2> bufferContents,
        bool enabled,
        float batteryCharge)
    {
        GeneratableReagents = generatableReagents;
        SelectedReagent = selectedReagent;
        BufferContents = bufferContents;
        Enabled = enabled;
        BatteryCharge = batteryCharge;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingSynthesizerToggleMessage : BoundUserInterfaceMessage
{
    public bool Enabled { get; }

    public PlumbingSynthesizerToggleMessage(bool enabled)
    {
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingSynthesizerSelectReagentMessage : BoundUserInterfaceMessage
{
    public string? ReagentId { get; }

    public PlumbingSynthesizerSelectReagentMessage(string? reagentId)
    {
        ReagentId = reagentId;
    }
}
