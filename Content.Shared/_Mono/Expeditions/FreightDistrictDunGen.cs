using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

public enum FreightSite : byte
{
    Warehouse,
    Clinic,
    Camp,
}

public sealed partial class FreightDistrictDunGen : IDunGenLayer
{
    [DataField(required: true)]
    public ProtoId<DungeonConfigPrototype> Warehouse;

    [DataField(required: true)]
    public int Radius;

    [DataField(required: true)]
    public int PatrolStep;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Ward;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Reception;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Quarters;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Canteen;

    [DataField(required: true)]
    public EntProtoId MedicalSign;

    [DataField(required: true)]
    public EntProtoId Bed;

    [DataField(required: true)]
    public EntProtoId MedicalLocker;

    [DataField(required: true)]
    public EntProtoId Curtain;

    [DataField(required: true)]
    public EntProtoId OpenCurtain;

    [DataField(required: true)]
    public EntProtoId Sink;

    [DataField(required: true)]
    public List<EntProtoId> Dressings = new();

    [DataField(required: true)]
    public EntProtoId BunkBottom;

    [DataField(required: true)]
    public EntProtoId BunkTop;

    [DataField(required: true)]
    public EntProtoId Locker;

    [DataField(required: true)]
    public EntProtoId Footlocker;

    [DataField(required: true)]
    public EntProtoId Television;

    [DataField(required: true)]
    public EntProtoId Manual;

    [DataField(required: true)]
    public EntProtoId KitchenSign;

    [DataField(required: true)]
    public EntProtoId Fridge;

    [DataField(required: true)]
    public EntProtoId Microwave;

    [DataField(required: true)]
    public EntProtoId Rations;

    [DataField(required: true)]
    public EntProtoId Chair;

    [DataField(required: true)]
    public List<EntProtoId> Dishes = new();
}
