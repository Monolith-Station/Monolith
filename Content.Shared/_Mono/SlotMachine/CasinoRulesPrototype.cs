using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.SlotMachine;

[Prototype]
public sealed partial class CasinoRulesPrototype : IPrototype
{
    public const string Outpost = "Outpost";

    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public TimeSpan Interval;
}
