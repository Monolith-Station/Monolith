using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector;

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
}
