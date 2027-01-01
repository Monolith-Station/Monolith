using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Plumbing;

[Serializable, NetSerializable]
public enum PlumbingReactorUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class PlumbingReactorBoundUserInterfaceState : BoundUserInterfaceState
{
    public Dictionary<string, FixedPoint2> ReagentTargets { get; }

    public Dictionary<string, FixedPoint2> BufferContents { get; }

    public Dictionary<string, FixedPoint2> OutputContents { get; }

    public bool Enabled { get; }

    public float TargetTemperature { get; }

    public float CurrentTemperature { get; }

    public PlumbingReactorBoundUserInterfaceState(
        Dictionary<string, FixedPoint2> reagentTargets,
        Dictionary<string, FixedPoint2> bufferContents,
        Dictionary<string, FixedPoint2> outputContents,
        bool enabled,
        float targetTemperature,
        float currentTemperature)
    {
        ReagentTargets = reagentTargets;
        BufferContents = bufferContents;
        OutputContents = outputContents;
        Enabled = enabled;
        TargetTemperature = targetTemperature;
        CurrentTemperature = currentTemperature;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingReactorToggleMessage : BoundUserInterfaceMessage
{
    public bool Enabled { get; }

    public PlumbingReactorToggleMessage(bool enabled)
    {
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingReactorSetTargetMessage : BoundUserInterfaceMessage
{
    public string ReagentId { get; }
    public FixedPoint2 Quantity { get; }

    public PlumbingReactorSetTargetMessage(string reagentId, FixedPoint2 quantity)
    {
        ReagentId = reagentId;
        Quantity = quantity;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingReactorRemoveTargetMessage : BoundUserInterfaceMessage
{
    public string ReagentId { get; }

    public PlumbingReactorRemoveTargetMessage(string reagentId)
    {
        ReagentId = reagentId;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingReactorClearTargetsMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class PlumbingReactorSetTemperatureMessage : BoundUserInterfaceMessage
{
    public float Temperature { get; }

    public PlumbingReactorSetTemperatureMessage(float temperature)
    {
        Temperature = temperature;
    }
}
