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
    public int DonationUnits;
    public int EntityCount;
    public int Payout;
    public int Balance;
    public Dictionary<StrategicResource, int>? Resources;

    public static string FormatDonation(int count, int units)
    {
        if (count == 0)
            return Loc.GetString("strategic-pad-donation-materials", ("units", units));
        if (units == 0)
            return Loc.GetString("strategic-pad-donation-items", ("count", count));

        return Loc.GetString("strategic-pad-donation", ("count", count), ("units", units));
    }
}

[Serializable, NetSerializable]
public sealed class StrategicResourcePadAppraiseMessage : BoundUserInterfaceMessage
{
}

[Serializable, NetSerializable]
public sealed class StrategicGunStockMessage : BoundUserInterfaceMessage
{
    public Guid Revision;
    public int OnPad;
    public int Ready;
    public int Anchored;
    public int MaxCompany;
    public int MaxPersonal;
    public Dictionary<string, int>? Company;
    public Dictionary<string, int>? Personal;
}

[Serializable, NetSerializable]
public sealed class StrategicGunTransferMessage : BoundUserInterfaceMessage
{
    public Guid Revision;
    public bool Personal;
    public string? Withdraw;
}

[Serializable, NetSerializable]
public sealed class StrategicResourcePadSellMessage : BoundUserInterfaceMessage
{
    public bool Donate;
}
