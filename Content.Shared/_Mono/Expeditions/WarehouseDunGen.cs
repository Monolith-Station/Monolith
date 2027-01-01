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
    public ProtoId<ContentTileDefinition> Hardstand;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Road;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Track;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Verge;

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> Stones = new();

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Gravel;

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> Pebbles = new();

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> Grime = new();

    [DataField(required: true)]
    public List<ProtoId<ContentTileDefinition>> TrimFloors = new();

    [DataField]
    public List<ProtoId<ContentTileDefinition>> MatchingWood = new();

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Trim;

    [DataField(required: true)]
    public float GravelChance;

    [DataField(required: true)]
    public float PebbleChance;

    [DataField(required: true)]
    public float GrimeChance;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Aisle;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Receiving;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Plate;

    [DataField(required: true)]
    public List<ProtoId<ContentTileDefinition>> Storage = new();

    [DataField(required: true)]
    public List<ProtoId<ContentTileDefinition>> Office = new();

    [DataField(required: true)]
    public List<ProtoId<ContentTileDefinition>> Workshop = new();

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
    public EntProtoId OpenShutter;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Stripe;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Loading;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Slow;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Stop;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Arrows;

    [DataField(required: true)]
    public EntProtoId Cone;

    [DataField(required: true)]
    public EntProtoId Fence;

    [DataField(required: true)]
    public EntProtoId Bricks;

    [DataField(required: true)]
    public EntProtoId Rubble;

    [DataField(required: true)]
    public EntProtoId Machine;

    [DataField(required: true)]
    public EntProtoId TrashCart;

    [DataField(required: true)]
    public List<EntProtoId> Refuse = new();

    [DataField(required: true)]
    public List<EntProtoId> Tires = new();

    [DataField(required: true)]
    public List<EntProtoId> YardClutter = new();

    [DataField(required: true)]
    public EntProtoId DockSign;

    [DataField(required: true)]
    public EntProtoId WorkshopSign;

    [DataField(required: true)]
    public EntProtoId NoticeBoard;

    [DataField(required: true)]
    public EntProtoId Mat;

    [DataField(required: true)]
    public List<EntProtoId> Racks = new();

    [DataField(required: true)]
    public List<EntProtoId> Containers = new();

    [DataField(required: true)]
    public List<EntProtoId> Freight = new();

    [DataField(required: true)]
    public List<EntProtoId> Parts = new();

    [DataField(required: true)]
    public EntProtoId Pallet;

    [DataField(required: true)]
    public List<EntProtoId> Packing = new();

    [DataField(required: true)]
    public List<EntProtoId> Crates = new();

    [DataField(required: true)]
    public List<EntProtoId> Desks = new();

    [DataField(required: true)]
    public List<EntProtoId> Chairs = new();

    [DataField(required: true)]
    public List<EntProtoId> Benches = new();

    [DataField(required: true)]
    public List<EntProtoId> Cabinets = new();

    [DataField(required: true)]
    public EntProtoId Stool;

    [DataField(required: true)]
    public EntProtoId Lamp;

    [DataField(required: true)]
    public EntProtoId LightPost;

    [DataField(required: true)]
    public EntProtoId Monitor;

    [DataField(required: true)]
    public List<EntProtoId> Plants = new();

    [DataField(required: true)]
    public List<EntProtoId> Amenities = new();

    [DataField(required: true)]
    public EntProtoId EndTable;

    [DataField(required: true)]
    public List<EntProtoId> Drinks = new();

    [DataField(required: true)]
    public EntProtoId SofaLeft;

    [DataField(required: true)]
    public EntProtoId SofaMiddle;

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
    public EntProtoId FoldingTable;

    [DataField(required: true)]
    public EntProtoId FoldingChair;

    [DataField(required: true)]
    public EntProtoId Supplies;
}
