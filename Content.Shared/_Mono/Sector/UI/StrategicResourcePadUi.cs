using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.UI;

[Serializable, NetSerializable]
public enum StrategicResourcePadUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class StrategicResourcePadBoundUserInterfaceState : BoundUserInterfaceState
{
    public bool SellEnabled;
    public bool CanSell;
    public int EntityCount;
    public int Payout;
    public int Balance;
    public Dictionary<StrategicResource, int>? Resources;
}

[Serializable, NetSerializable]
public sealed class StrategicResourcePadAppraiseMessage : BoundUserInterfaceMessage
{
}

[Serializable, NetSerializable]
public sealed class StrategicResourcePadSellMessage : BoundUserInterfaceMessage
{
}
