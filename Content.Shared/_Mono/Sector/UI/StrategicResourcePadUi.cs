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
public sealed class StrategicGunStockMessage : BoundUserInterfaceMessage
{
    public int OnPad;
    public int MaxCompany;
    public int MaxPersonal;
    public Dictionary<string, int>? Company;
    public Dictionary<string, int>? Personal;
}

[Serializable, NetSerializable]
public sealed class StrategicGunTransferMessage : BoundUserInterfaceMessage
{
    public bool Personal;
    public string? Withdraw;
}

[Serializable, NetSerializable]
public sealed class StrategicResourcePadSellMessage : BoundUserInterfaceMessage
{
}
