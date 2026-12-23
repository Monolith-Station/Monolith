using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.UI;

[Serializable, NetSerializable]
public enum StrategicStockpileUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class StrategicStockpileOfferDto
{
    public string OfferId = string.Empty;
    public string Name = string.Empty;
    public Dictionary<StrategicResource, int> Resources = new();
    public int CashCost;
    public bool CanAffordPools;
    public bool CanAffordCash;
}

[Serializable, NetSerializable]
public sealed class StrategicStockpileBoundUserInterfaceState : BoundUserInterfaceState
{
    public string OutpostName = string.Empty;
    public ProtoId<CompanyPrototype>? Owner;
    public bool BuyEnabled;
    public bool SellEnabled;
    public int Balance;
    public int PassiveIncome;
    public float PassiveInterval;
    public Dictionary<StrategicResource, int> ResourcePrices = new();
    public Dictionary<StrategicResource, int> Pools = new();
    public List<StrategicStockpileOfferDto> Offers = [];
    public bool IsOwner;
}

[Serializable, NetSerializable]
public sealed class StrategicStockpileBuyMessage : BoundUserInterfaceMessage
{
    public string OfferId = string.Empty;
    public int Amount = 1;
    public int ExpectedCashCost;
}

[Serializable, NetSerializable]
public sealed class StrategicStockpileWithdrawMessage : BoundUserInterfaceMessage
{
    public int Amount;
}
