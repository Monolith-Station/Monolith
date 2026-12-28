using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Persistence;

[Prototype]
public sealed partial class PoiPersistenceRulesPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public EntityWhitelist Exclude = new();

    [DataField]
    public List<EntityWhitelist> AllowUnanchored = new();

    [DataField(required: true)]
    public HashSet<string> SuppressFills = new();

    [DataField(required: true)]
    public HashSet<string> ResetComponents = new();

    [DataField]
    public Dictionary<string, string[]> ResetByComponent = new();

    [DataField]
    public Dictionary<string, string[]> RemoveMissingReferences = new();

    [DataField]
    public Dictionary<string, string[]> DisableOnRestore = new();

    [DataField(required: true)]
    public Dictionary<string, string[]> ResetFields = new();
}
