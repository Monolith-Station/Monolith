using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

[DataDefinition]
public sealed partial class DistrictLevels
{
    [DataField(required: true)] public EntProtoId Stairs;
    [DataField(required: true)] public EntProtoId Eaves;
    [DataField(required: true)] public EntProtoId RoofCorner;
    [DataField(required: true)] public ProtoId<ContentTileDefinition> Shingles;
    [DataField(required: true)] public EntProtoId Handrail;
    [DataField(required: true)] public EntProtoId CornerRail;
    [DataField(required: true)] public EntProtoId Sandbag;
    [DataField(required: true)] public EntProtoId StairSign;
    [DataField(required: true)] public EntProtoId Climate;
    [DataField(required: true)] public float TileBreakScale;
    [DataField(required: true)] public int Towers;
    [DataField(required: true)] public int ServiceStops;
    [DataField(required: true)] public int ServiceWings;
    [DataField(required: true)] public int ServiceRooms;
    [DataField(required: true)] public List<EntProtoId> Mattresses = new();
    [DataField(required: true)] public List<EntProtoId> Wrecks = new();
    [DataField(required: true)] public List<EntProtoId> Litter = new();
    [DataField(required: true)] public List<EntProtoId> Wrappers = new();
    [DataField(required: true)] public EntProtoId ScrapPaper;
    [DataField(required: true)] public EntProtoId OfficeRug;
    [DataField(required: true)] public EntProtoId BrokenChair;
    [DataField(required: true)] public EntProtoId WasteBin;
    [DataField(required: true)] public EntProtoId Catwalk;
    [DataField(required: true)] public EntProtoId WorkshopShelf;
    [DataField(required: true)] public List<ProtoId<ContentTileDefinition>> Concrete = new();
    [DataField(required: true)] public float DirtChance;
    [DataField(required: true)] public int LightSpacing;
    [DataField(required: true)] public ProtoId<BiomeTemplatePrototype> Bedrock;
    [DataField(required: true)] public ProtoId<ContentTileDefinition> CaveFloor;
    [DataField(required: true)] public int CaveLinks;
    [DataField(required: true)] public float ChamberChance;
}
