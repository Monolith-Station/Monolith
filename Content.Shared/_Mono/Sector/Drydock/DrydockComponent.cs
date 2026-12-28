using Content.Shared._Mono.Company;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Drydock;

[RegisterComponent]
public sealed partial class DrydockComponent : Component
{
    [DataField(required: true)]
    public EntProtoId DeedPrototype;

    [DataField]
    public float RepairRatePerSecond = 0.02f;

    [DataField]
    public float ExpediteRateMultiplier = 4f;

    [DataField]
    public float ExpeditePartsMultiplier = 2.5f;

    [DataField]
    public Dictionary<VesselSize, int> PartsCostBySize = new()
    {
        [VesselSize.Micro] = 25,
        [VesselSize.Small] = 80,
        [VesselSize.Medium] = 250,
        [VesselSize.Large] = 700,
    };

    [DataField]
    public Dictionary<VesselSize, int> LaunchFuelCostBySize = new()
    {
        [VesselSize.Micro] = 2,
        [VesselSize.Small] = 5,
        [VesselSize.Medium] = 30,
        [VesselSize.Large] = 100,
    };

    [DataField]
    public Dictionary<VesselSize, int> LaunchMunitionsCostBySize = new()
    {
        [VesselSize.Micro] = 1,
        [VesselSize.Small] = 5,
        [VesselSize.Medium] = 15,
        [VesselSize.Large] = 30,
    };

    [DataField]
    public int MaxStoredHulls = 8;

    [DataField]
    public bool AllowPersonalStorage = true;

    [DataField]
    public int MaxPersonalHulls = 2;

    [DataField]
    public bool PersonalRequireMatchingCompany;

    [DataField]
    public List<ProtoId<CompanyPrototype>> AuthorizedCompanies = [];

    [DataField]
    public float HullUpkeepPartsPerHour = 1f;

    [DataField]
    public int HullCrossRoundPartsExtra = 15;

    [DataField]
    public float HullUpkeepIntervalSeconds = 3600f;

    [DataField]
    public TimeSpan NextHullUpkeep;

    // Note - Be careful of setting this to true, I only have it available because it seemed like it would be useful in edge cases.
    // This is pretty buggy, and it can let you skip a lot of the repair process left since it goes off the SRD data.
    [DataField]
    public bool AllowPartialLaunch;

    [DataField]
    public List<DrydockRepairDamageTier> PartialLaunchTiers = [];

    [DataField]
    public List<StoredHullRecord> StoredHulls = [];

    [DataField]
    public int MaxCompanyGuns = 100;

    [DataField]
    public int MaxPersonalGuns = 20;

    public Dictionary<string, int> CompanyGuns = new();
    public Dictionary<string, Dictionary<string, int>> PersonalGuns = new(StringComparer.OrdinalIgnoreCase);
}
