using Content.Shared.Maps;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent]
public sealed partial class CrocusTacticalMapComponent : Component
{
    [DataField(required: true)] public ProtoId<CrocusTacticalMapPrototype> Chart;
}

[Prototype]
public sealed partial class CrocusTacticalMapPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [DataField(required: true)] public Box2i Bounds;
    [DataField(required: true)] public Dictionary<ProtoId<ContentTileDefinition>, Color> Terrain = new();
    [DataField] public Dictionary<int, ProtoId<ContentTileDefinition>> Water = new();
    [DataField(required: true)] public int MaxMarks;
    [DataField(required: true)] public int MaxMarksPerUser;
    [DataField(required: true)] public int MaxStrokePoints;
    [DataField(required: true)] public int MaxLabelLength;
    [DataField(required: true)] public TimeSpan EditDelay;
}
