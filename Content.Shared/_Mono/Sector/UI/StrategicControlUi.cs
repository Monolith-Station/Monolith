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
    public int? MinOwnerPrice;
    public int? OwnerPrice;
    public bool Enabled;
}

[Serializable, NetSerializable]
public sealed record StrategicReplacementOfferDto(string OfferId, NetEntity Target, string Name, string? Destination, int Price);

[Serializable, NetSerializable]
public sealed class StrategicControlReplacementMessage : BoundUserInterfaceMessage
{
    public string OfferId = string.Empty;
    public NetEntity Target;
    public int Price;
    public uint OwnershipRevision;
}

[Serializable, NetSerializable]
public record struct StrategicBusStop(NetEntity Grid, uint ControlRevision, bool Enabled);

[Serializable, NetSerializable]
public sealed class StrategicControlToggleBusStopMessage : BoundUserInterfaceMessage
{
    public StrategicBusStop Expected;
}

[Serializable, NetSerializable]
public sealed class StrategicControlUpdateMessage : BoundUserInterfaceMessage
{
    public string OutpostName = string.Empty;
    public ProtoId<CompanyPrototype>? Claimant;
    public ProtoId<CompanyPrototype>? Owner;
    public SectorControl Control;
    public float ClaimProgress;
    public bool Relinquishing;
    public bool CanClaim;
    public bool IsOperator;
    public int CaptureSeconds;
    public StrategicInterlock[] Defenses = [];
    public int BankBalance;
    public int Cleared;
    public StrategicChallenge? Challenge;
    public int InterlockSeconds;
    public StrategicBusStop? BusStop;
    public bool BuyEnabled;
    public bool SellEnabled;
    public Dictionary<StrategicResource, int> ResourcePrices = new();
    public Dictionary<StrategicResource, int> Pools = new();
    public Vector2 WorldPos;
    public List<StrategicControlShopOfferDto> ShopOffers = [];
    public StrategicReplacementOfferDto[] Replacements = [];
    public uint OwnershipRevision;
    public ProtoId<CompanyPrototype>[] DrydockExtraCompanies = [];
    public bool IsOwner;
    public int RenameFee;
    public Guid RenameQuote;
}

[Serializable, NetSerializable]
public sealed class StrategicControlClaimMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class StrategicControlShopPriceMessage : BoundUserInterfaceMessage
{
    public string OfferId = string.Empty;
    public uint OwnershipRevision;
    public int? ExpectedOwnerPrice;
    public int? OwnerPrice;
}

[Serializable, NetSerializable]
public sealed class StrategicControlRenameMessage : BoundUserInterfaceMessage
{
    public Guid Quote;
    public int Fee;
    public string Name = string.Empty;
    public string Previous = string.Empty;
    public ProtoId<CompanyPrototype>? Owner;

    public static string? GetNameError(string name, string current)
    {
        if (name is not { Length: >= 2 and <= 24 })
            return "strategic-control-name-length";

        var separator = true;
        foreach (var c in name)
        {
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9')
                separator = false;
            else if (c is not (' ' or '-'))
                return "strategic-control-name-invalid";
            else if (separator)
                return "strategic-control-name-separator";
            else
                separator = true;
        }

        if (separator)
            return "strategic-control-name-separator";

        return string.Equals(current, name, StringComparison.OrdinalIgnoreCase)
            ? "strategic-control-name-unchanged"
            : null;
    }
}

[Serializable, NetSerializable]
public sealed class StrategicControlRelinquishMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class StrategicControlTransferMessage : BoundUserInterfaceMessage
{
    public string CompanyId = string.Empty;
}

[Serializable, NetSerializable]
public sealed class StrategicControlInterlockMessage : BoundUserInterfaceMessage
{
    public int ChallengeId;
    public byte[] Moves = [];
}

[Serializable, NetSerializable]
public sealed class StrategicControlInstallMessage : BoundUserInterfaceMessage
{
    public StrategicInterlock Kind;
    public int ExpectedCount;
}

[Serializable, NetSerializable]
public sealed class StrategicControlSetTradeMessage : BoundUserInterfaceMessage
{
    public bool? BuyEnabled;
    public bool? SellEnabled;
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
