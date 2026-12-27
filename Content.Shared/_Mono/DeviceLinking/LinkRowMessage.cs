using Robust.Shared.Serialization;

namespace Content.Shared.DeviceNetwork;

[Serializable, NetSerializable]
public sealed class LinkRowMessage(bool column, int count, bool defaults) : BoundUserInterfaceMessage
{
    public bool Column = column;
    public int Count = count;
    public bool Defaults = defaults;
}
