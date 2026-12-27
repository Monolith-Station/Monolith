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
    [DataField(required: true)] public HashSet<VesselClass> MilitaryClasses = new();
    [DataField(required: true)] public HashSet<VesselClass> CapitalClasses = new();
    [DataField(required: true)] public Dictionary<ShipyardConsoleUiKey, List<EntProtoId>> FactionLoot = new();
    [DataField(required: true)] public List<EntProtoId> Valuables = new();
    [DataField(required: true)] public List<EntProtoId> Salvage = new();
    [DataField(required: true)] public List<EntProtoId> Debris = new();
    [DataField(required: true)] public List<List<EntProtoId>> Infestations = new();
    [DataField(required: true)] public List<EntProtoId> Rocks = new();
    [DataField(required: true)] public List<ProtoId<DecalPrototype>> Rubble = new();
    [DataField(required: true)] public List<ProtoId<DecalPrototype>> Grime = new();
    [DataField(required: true)] public List<ProtoId<DecalPrototype>> Scars = new();
    [DataField(required: true)] public EntityWhitelist Strip = new();
    [DataField(required: true)] public EntityWhitelist Disable = new();
    [DataField(required: true)] public EntityWhitelist Computers = new();
    [DataField(required: true)] public EntityWhitelist Fragile = new();
    [DataField(required: true)] public Dictionary<EntProtoId, EntProtoId> Wreckage = new();

    [DataField(required: true)] public int TilesPerImpact;
    [DataField(required: true)] public float ImpactRadius;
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
}

public enum WreckTier : byte
{
    Civilian,
    Military,
    Capital,
}
