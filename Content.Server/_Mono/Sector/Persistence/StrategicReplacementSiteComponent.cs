using Content.Shared._Mono.Sector.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

[RegisterComponent, UnsavedComponent]
public sealed partial class StrategicReplacementSiteComponent : Component
{
    public Dictionary<EntProtoId, StrategicReplacementSlot> Slots = new();
}

public sealed class StrategicReplacementSlot(StrategicReplacementPrototype offer, int expected, List<EntityUid> equipment)
{
    public StrategicReplacementPrototype Offer = offer;
    public int Expected = expected;
    public int Remaining = expected - equipment.Count;
    public List<EntityUid> Equipment = equipment;
    public EntityUid? Packed;
}

[RegisterComponent]
public sealed partial class StrategicReplacementBindingComponent : Component
{
    [DataField(required: true)] public string SiteKey = string.Empty;
    [DataField] public string SiteName = string.Empty;
}
