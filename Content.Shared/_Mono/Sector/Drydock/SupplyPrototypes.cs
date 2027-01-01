using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Drydock;

[Prototype]
public sealed partial class DrydockLoadingListPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public List<ProtoId<DrydockLoadingOfferPrototype>> Offers = [];

    [DataField]
    public HashSet<EntProtoId> CanisterTanks = [];
}

[Prototype]
public sealed partial class DrydockLoadingOfferPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public EntProtoId Product;

    [DataField(required: true)]
    public HashSet<EntProtoId> Targets = [];

    [DataField(required: true)]
    public string Kind = default!;

    [DataField(required: true)]
    public HashSet<LoadSource> Sources = [];

    [DataField]
    public HashSet<EntProtoId> StockVariants = [];

    [DataField(required: true)]
    public string Unit = default!;

    [DataField(required: true)]
    public int UnitsPerPack;

    [DataField]
    public int CashCost;

    [DataField]
    public Dictionary<StrategicResource, int> ResourceCost = [];

    [DataField(required: true)]
    public int LoadingFee;

    [DataField]
    public ProtoId<StrategicShopOfferPrototype>? ShopOffer;
}
