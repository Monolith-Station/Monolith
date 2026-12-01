using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Drydock;

[RegisterComponent]
public sealed partial class DrydockComponent : Component
{
    [DataField(required: true)]
    public EntProtoId DeedPrototype;

    [DataField]
    public float RepairRatePerSecond = 0.03f;

    [DataField]
    public float PartsCostPerFullRepair = 100f;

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
    public List<StoredHullRecord> StoredHulls = new();
}
