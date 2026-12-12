using System.Numerics;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.UI;

[Serializable, NetSerializable]
public enum StrategicControlUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class StrategicControlShopOfferDto
{
    public string OfferId = string.Empty;
    public string Name = string.Empty;
    public Dictionary<StrategicResource, int> Resources = new();
    public int CashCost;
    public bool Enabled;
}

[Serializable, NetSerializable]
public sealed class StrategicControlCompanyDto
{
    public string Id = string.Empty;
    public string Name = string.Empty;
}

[Serializable, NetSerializable]
public sealed class StrategicControlBoundUserInterfaceState : BoundUserInterfaceState
{
    public string OutpostName = string.Empty;
    public string? OwnerName;
    public ProtoId<CompanyPrototype>? Owner;
    public SectorControl Control;
    public float ClaimProgress;
    public bool Relinquishing;
    public bool BuyEnabled;
    public bool SellEnabled;
    public Dictionary<StrategicResource, int> ResourcePrices = new();
    public Dictionary<StrategicResource, int> Pools = new();
    public Vector2 WorldPos;
    public int SectorX;
    public int SectorY;
    public int SectorRadius;
    public List<StrategicControlShopOfferDto> ShopOffers = [];
    public List<StrategicControlCompanyDto> DrydockExtraCompanies = [];
    public List<StrategicControlCompanyDto> AvailableCompanies = [];
    public bool IsOwner;
}

[Serializable, NetSerializable]
public sealed class StrategicControlClaimMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class StrategicControlRelinquishMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class StrategicControlSetTradeMessage : BoundUserInterfaceMessage
{
    public bool BuyEnabled;
    public bool SellEnabled;
    public Dictionary<StrategicResource, int> ResourcePrices = new();
}

[Serializable, NetSerializable]
public sealed class StrategicControlSetShopOfferMessage : BoundUserInterfaceMessage
{
    public string OfferId = string.Empty;
    public bool Enabled;
}

[Serializable, NetSerializable]
public sealed class StrategicControlAddDrydockCompanyMessage : BoundUserInterfaceMessage
{
    public string CompanyId = string.Empty;
}

[Serializable, NetSerializable]
public sealed class StrategicControlRemoveDrydockCompanyMessage : BoundUserInterfaceMessage
{
    public string CompanyId = string.Empty;
}
