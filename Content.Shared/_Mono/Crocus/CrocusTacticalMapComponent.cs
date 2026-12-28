using System.Numerics;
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
    [DataField] public Dictionary<LocId, Vector2> Landmarks = new();
    [DataField] public Dictionary<int, List<Vector2>> Stairs = new();
}
