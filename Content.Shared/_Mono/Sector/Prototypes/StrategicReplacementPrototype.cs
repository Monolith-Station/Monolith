using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Prototypes;

[Prototype]
public sealed partial class StrategicReplacementPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;

    [DataField(required: true)] public EntProtoId Equipment;
    [DataField(required: true)] public int Price;
    [DataField] public bool Console;
    [DataField] public bool RemoteRecovery;
}
