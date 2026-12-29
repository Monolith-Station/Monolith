using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Prototypes;

[Prototype]
public sealed partial class StrategicShopOfferPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public EntProtoId Product;

    [DataField]
    public Dictionary<StrategicResource, int> ResourceCost = new();

    [DataField]
    public int CashCost;

    public const int MaxOwnerPrice = 1000000;
    public bool CanSetOwnerPrice
    {
        get
        {
            if (CashCost <= 0)
                return false;
            foreach (var amount in ResourceCost.Values)
            {
                if (amount > 0)
                    return true;
            }
            return false;
        }
    }
}
