using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Persistence;

[Prototype]
public sealed partial class CharacterPersistenceRulesPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public HashSet<string> Transient = new();

    [DataField(required: true)]
    public HashSet<string> Reinitialize = new();

    [DataField(required: true)]
    public Dictionary<string, string[]> ResetFields = new();

    [DataField]
    public Dictionary<string, string[]> RelativeTimes = new();

    [DataField]
    public Dictionary<string, string[]> OwnedEntities = new();
}
