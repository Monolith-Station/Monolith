using Content.Shared.Decals;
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
    public ProtoId<ContentTileDefinition> Plating;

    [DataField(required: true)]
    public EntProtoId Grille;

    [DataField(required: true)]
    public EntProtoId OfficeDoor;

    [DataField(required: true)]
    public EntProtoId WorkshopDoor;

    [DataField(required: true)]
    public EntProtoId Shutter;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Stripe;

    [DataField(required: true)]
    public EntProtoId Mat;

    [DataField(required: true)]
    public EntProtoId Rack;

    [DataField(required: true)]
    public List<EntProtoId> Containers = new();

    [DataField(required: true)]
    public List<EntProtoId> Freight = new();

    [DataField(required: true)]
    public List<EntProtoId> Parts = new();

    [DataField(required: true)]
    public EntProtoId Pallet;

    [DataField(required: true)]
    public EntProtoId Packing;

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
    public EntProtoId Monitor;

    [DataField(required: true)]
    public EntProtoId Plant;

    [DataField(required: true)]
    public EntProtoId SofaLeft;

    [DataField(required: true)]
    public EntProtoId SofaRight;

    [DataField(required: true)]
    public List<EntProtoId> Filing = new();

    [DataField(required: true)]
    public List<EntProtoId> Stationery = new();

    [DataField(required: true)]
    public List<EntProtoId> OfficeClutter = new();

    [DataField(required: true)]
    public EntProtoId Tools;

    [DataField(required: true)]
    public EntProtoId Supplies;
}
