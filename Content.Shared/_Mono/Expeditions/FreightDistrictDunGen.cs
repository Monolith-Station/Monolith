using Content.Shared.Decals;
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

    [DataField]
    public int GridExtent = 96;

    [DataField]
    public List<Dictionary<ProtoId<ContentTileDefinition>, ProtoId<ContentTileDefinition>>> FloorPalettes = new();

    [DataField]
    public int StreetlightSpacing = 15;

    [DataField]
    public int ParkBlocks = 1;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Lawn;

    [DataField(required: true)]
    public EntProtoId Tree;

    [DataField(required: true)]
    public EntProtoId ParkBench;

    [DataField]
    public int Roadblocks;

    [DataField(required: true)]
    public EntProtoId RoadblockBarrier;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> RoadEdge;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> RoadCorner;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> RoadBend;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> StopLine;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> SkidStart;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> SkidEnd;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> FirstAidMark;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> GalleryLine;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> TriageLine;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> LaneLine;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> StandClear;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> LoadingBox;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Drain;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Scuff;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Threshold;

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> BayNumbers = new();

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> LoadingText = new();

    [DataField]
    public Dictionary<ProtoId<DecalPrototype>, Color> MarkingColors = new();

    [DataField(required: true)]
    public EntProtoId CanteenCup;

    [DataField(required: true)]
    public ProtoId<DecalPrototype> Spill;

    [DataField(required: true)]
    public EntProtoId CableOffcut;

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> Shrubs = new();

    [DataField(required: true)]
    public List<ProtoId<DecalPrototype>> Flowers = new();

    [DataField(required: true)]
    public List<FreightStop> Stops = new();

    [DataField(required: true)]
    public List<EntProtoId> Salvage = new();

    [DataField(required: true)]
    public EntProtoId ScrapPile;

    [DataField(required: true)]
    public List<EntProtoId> Veins = new();

    [DataField(required: true)]
    public List<EntProtoId> Wreckage = new();

    [DataField(required: true)]
    public EntProtoId MiningKit;

    [DataField(required: true)]
    public EntProtoId Surplus;

    [DataField(required: true)]
    public List<EntProtoId> ClinicWalls = new();

    [DataField(required: true)]
    public List<EntProtoId> HousingWalls = new();

    [DataField(required: true)]
    public List<EntProtoId> CommercialWalls = new();

    [DataField(required: true)]
    public List<EntProtoId> TerraceWalls = new();

    [DataField(required: true)]
    public List<EntProtoId> IndustrialWalls = new();

    [DataField(required: true)]
    public List<EntProtoId> FoundryWalls = new();

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> WorkPad;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Trail;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Gym;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Concourse;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Border;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Market;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Diner;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Parquet;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Boards;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Lounge;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Study;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> ReadingRoom;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Booth;

    [DataField(required: true)]
    public EntProtoId BenchLeft;

    [DataField(required: true)]
    public EntProtoId BenchRight;

    [DataField(required: true)]
    public EntProtoId Armchair;

    [DataField(required: true)]
    public EntProtoId LoungeChair;

    [DataField(required: true)]
    public EntProtoId Coffee;

    [DataField(required: true)]
    public EntProtoId Water;

    [DataField(required: true)]
    public EntProtoId Towel;

    [DataField(required: true)]
    public EntProtoId Gloves;

    [DataField(required: true)]
    public EntProtoId WeightRack;

    [DataField(required: true)]
    public EntProtoId Groceries;

    [DataField(required: true)]
    public EntProtoId Dresser;

    [DataField(required: true)]
    public EntProtoId Nightstand;

    [DataField(required: true)]
    public EntProtoId CoatRack;

    [DataField(required: true)]
    public EntProtoId LinenHamper;

    [DataField(required: true)]
    public EntProtoId ParlorTable;

    [DataField(required: true)]
    public EntProtoId SingleBed;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Matting;

    [DataField(required: true)]
    public EntProtoId WeightBench;

    [DataField(required: true)]
    public EntProtoId PunchingBag;

    [DataField(required: true)]
    public EntProtoId Bookshelf;

    [DataField(required: true)]
    public EntProtoId DisplayShelf;

    [DataField(required: true)]
    public EntProtoId LibrarySign;

    [DataField(required: true)]
    public EntProtoId ReceptionSign;

    [DataField(required: true)]
    public EntProtoId WarmLamp;

    [DataField(required: true)]
    public EntProtoId ResearchSign;

    [DataField(required: true)]
    public EntProtoId SurplusSign;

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
    public ProtoId<ContentTileDefinition> Treatment;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Surgery;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Kitchen;

    [DataField(required: true)]
    public EntProtoId GlassDoor;

    [DataField(required: true)]
    public EntProtoId BedSheet;

    [DataField(required: true)]
    public EntProtoId Counter;

    [DataField(required: true)]
    public EntProtoId CounterBend;

    [DataField(required: true)]
    public EntProtoId CounterIntersect;

    [DataField(required: true)]
    public EntProtoId CounterCross;

    [DataField(required: true)]
    public EntProtoId InstrumentTable;

    [DataField(required: true)]
    public EntProtoId Defibrillator;

    [DataField(required: true)]
    public EntProtoId OperatingTable;

    [DataField(required: true)]
    public EntProtoId Stretcher;

    [DataField(required: true)]
    public EntProtoId EmptyMedkit;

    [DataField(required: true)]
    public EntProtoId PatientCharts;

    [DataField(required: true)]
    public EntProtoId TheatreSign;

    [DataField]
    public int ResuscitationLots;

    [DataField(required: true)]
    public EntProtoId MedicalLoot;

    [DataField(required: true)]
    public EntProtoId Bin;

    [DataField(required: true)]
    public EntProtoId Paper;

    [DataField(required: true)]
    public EntProtoId Pantry;

    [DataField(required: true)]
    public EntProtoId OpenCurtain;

    [DataField(required: true)]
    public EntProtoId Sink;

    [DataField(required: true)]
    public List<EntProtoId> Dressings = new();

    [DataField(required: true)]
    public EntProtoId Bunk;

    [DataField(required: true)]
    public EntProtoId Stool;

    [DataField(required: true)]
    public EntProtoId Locker;

    [DataField(required: true)]
    public EntProtoId Footlocker;

    [DataField(required: true)]
    public EntProtoId EvacuationFootlocker;

    [DataField(required: true)]
    public EntProtoId EvacuationCabinet;

    [DataField(required: true)]
    public EntProtoId EvacuationPacking;

    [DataField(required: true)]
    public EntProtoId Vending;

    [DataField(required: true)]
    public List<EntProtoId> ArcadeCabinets = new();

    [DataField(required: true)]
    public EntProtoId TabletopGames;

    [DataField(required: true)]
    public EntProtoId Barware;

    [DataField(required: true)]
    public List<EntProtoId> LabSalvage = new();

    [DataField(required: true)]
    public EntProtoId LabEquipment;

    [DataField(required: true)]
    public EntProtoId ResearchDisk;

    [DataField(required: true)]
    public EntProtoId WeaponCase;

    [DataField(required: true)]
    public EntProtoId Ammunition;

    [DataField(required: true)]
    public List<EntProtoId> SurplusStock = new();

    [DataField(required: true)]
    public EntProtoId Reading;

    [DataField(required: true)]
    public EntProtoId PostalSupplies;

    [DataField(required: true)]
    public EntProtoId Parcels;

    [DataField(required: true)]
    public EntProtoId GardenSupplies;

    [DataField(required: true)]
    public EntProtoId KitchenSign;

    [DataField(required: true)]
    public EntProtoId Fridge;

    [DataField(required: true)]
    public EntProtoId Freezer;

    [DataField(required: true)]
    public EntProtoId Stove;

    [DataField(required: true)]
    public EntProtoId Microwave;

    [DataField(required: true)]
    public EntProtoId Rations;

    [DataField(required: true)]
    public EntProtoId Chair;

    [DataField(required: true)]
    public EntProtoId EvacuationChair;

    [DataField(required: true)]
    public EntProtoId IndustrialRack;

    [DataField(required: true)]
    public EntProtoId FoundrySalvageFrame;

    [DataField(required: true)]
    public EntProtoId FoundryWelder;

    [DataField(required: true)]
    public List<EntProtoId> Dishes = new();
}

[DataDefinition]
public sealed partial class FreightStop
{
    [DataField(required: true)]
    public EntProtoId Wall;

    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Floor;

    [DataField(required: true)]
    public EntProtoId Sign;

    [DataField(required: true)]
    public EntProtoId Bench;

    [DataField(required: true)]
    public EntProtoId Cargo;

    [DataField(required: true)]
    public List<EntProtoId> Stock = new();
}
