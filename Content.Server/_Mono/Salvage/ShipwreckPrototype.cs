using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Decals;
using Content.Shared.Destructible.Thresholds;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Salvage;

[Prototype]
public sealed partial class ShipwreckPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;

    [DataField(required: true)] public Dictionary<WreckTier, float> Weights = new();
    [DataField(required: true)] public HashSet<ShipyardConsoleUiKey> CivilianYards = new();
    [DataField(required: true)] public HashSet<ShipyardConsoleUiKey> MilitaryYards = new();
    [DataField(required: true)] public HashSet<VesselClass> MilitaryClasses = new();
    [DataField(required: true)] public HashSet<VesselClass> CapitalClasses = new();
    [DataField(required: true)] public Dictionary<ShipyardConsoleUiKey, WreckLootPool> FactionLoot = new();
    [DataField(required: true)] public float RareFactionLootChance;
    [DataField(required: true)] public List<EntProtoId> Valuables = new();
    [DataField(required: true)] public List<EntProtoId> Salvage = new();
    [DataField(required: true)] public List<EntProtoId> Debris = new();
    [DataField(required: true)] public List<List<EntProtoId>> Infestations = new();
    [DataField(required: true)] public List<EntProtoId> Rocks = new();
    [DataField(required: true)] public List<ProtoId<DecalPrototype>> Rubble = new();
    [DataField(required: true)] public List<ProtoId<DecalPrototype>> Grime = new();
    [DataField(required: true)] public List<ProtoId<DecalPrototype>> Scars = new();
    [DataField(required: true)] public EntityWhitelist Strip = new();
    [DataField(required: true)] public EntityWhitelist Machinery = new();
    [DataField(required: true)] public EntityWhitelist Computers = new();
    [DataField(required: true)] public EntityWhitelist Fragile = new();
    [DataField(required: true)] public Dictionary<EntProtoId, List<EntProtoId>> Wreckage = new();

    [DataField(required: true)] public List<WreckRegion> Regions = new();
    [DataField(required: true)] public int TilesPerImpact;
    [DataField(required: true)] public float MinImpactRadius;
    [DataField(required: true)] public float MaxImpactRadius;
    [DataField(required: true)] public float RockChance;
    [DataField(required: true)] public MinMax RockTiles;
    [DataField(required: true)] public float RockEdgeChance;
    [DataField(required: true)] public float GirderChance;
    [DataField(required: true)] public float WallDamageChance;
    [DataField(required: true)] public float FrameChance;
    [DataField(required: true)] public float RustChance;
    [DataField(required: true)] public float FragileDamageChance;
    [DataField(required: true)] public float GrimeChance;
    [DataField(required: true)] public float DebrisChance;
    [DataField(required: true)] public int CacheRolls;
    [DataField(required: true)] public int CapitalCacheRolls;
    [DataField(required: true)] public int MinMobs;
    [DataField(required: true)] public int TilesPerMob;
    [DataField(required: true)] public int MaxMobs;
    [DataField(required: true)] public int TilesPerSalvage;
    [DataField(required: true)] public int MaxSalvage;
    [DataField] public WreckSurveySettings? Survey;
}

[DataDefinition]
public sealed partial class WreckRegion
{
    [DataField(required: true)] public float MinDistance;

    /// <summary>
    /// Percent chance of losing machinery outside an impact. Rolled once per wreck and used to scale hull damage and debris.
    /// </summary>
    [DataField(required: true)] public MinMax Destruction;
    [DataField] public bool BreakHelm;
    [DataField] public float PristineChance;
}

[DataDefinition]
public sealed partial class WreckSurveySettings
{
    [DataField(required: true)] public List<ProtoId<VesselPrototype>> Hulls = new();
    [DataField(required: true)] public int RewardPerKm;
    [DataField(required: true)] public EntProtoId Record;
    [DataField(required: true)] public EntProtoId Artifact;
    [DataField(required: true)] public List<WreckSurveyLayout> Layouts = new();
}

[DataDefinition]
public sealed partial class WreckSurveyLayout
{
    [DataField(required: true)] public EntProtoId Recorder;
    [DataField(required: true)] public int Reward;
    [DataField(required: true)] public float ArtifactChance;
    [DataField(required: true)] public LocId Log;
    [DataField] public WreckSurveySignal? Signal;
}

[DataDefinition]
public sealed partial class WreckSurveySignal
{
    [DataField(required: true)] public EntProtoId Source;
    [DataField(required: true)] public int MinSeparation;
    [DataField(required: true)] public TimeSpan ScanLifetime;
}

[DataDefinition]
public sealed partial class WreckLootPool
{
    [DataField(required: true)] public List<EntProtoId> Common = new();
    [DataField] public List<EntProtoId> Rare = new();
}

public enum WreckTier : byte
{
    Civilian,
    Military,
    Capital,
}
