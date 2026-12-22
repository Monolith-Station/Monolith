using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

public sealed partial class WarehouseDunGen : IDunGenLayer
{
    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Yard;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Aisle;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Storage;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Office;

    [DataField(required: true)]
    public EntProtoId Wall;

    [DataField(required: true)]
    public EntProtoId Window;

    [DataField(required: true)]
    public EntProtoId Rack;

    [DataField(required: true)]
    public List<EntProtoId> Crates = new();

    [DataField(required: true)]
    public EntProtoId Desk;

    [DataField(required: true)]
    public EntProtoId Chair;

    [DataField(required: true)]
    public EntProtoId Bench;

    [DataField(required: true)]
    public EntProtoId Lamp;

    [DataField(required: true)]
    public EntProtoId OfficeClutter;

    [DataField(required: true)]
    public EntProtoId Tools;

    [DataField(required: true)]
    public EntProtoId Supplies;
}
