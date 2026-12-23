using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Prototypes;

[Prototype]
public sealed partial class StrategicTradeContributionPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public EntProtoId GoodPrototype;

    [DataField(required: true)]
    public Dictionary<StrategicResource, int> Resources = new();
}
