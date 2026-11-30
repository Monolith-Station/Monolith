using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Drydock;

[RegisterComponent]
public sealed partial class DrydockComponent : Component
{
    [DataField(required: true)]
    public EntProtoId DeedPrototype;

    [DataField]
    public float RepairRatePerSecond = 0.0001f;

    [DataField]
    public float PartsCostPerFullRepair = 100f;

    [DataField]
    public Dictionary<VesselSize, int> LaunchFuelCostBySize = new()
    {
        [VesselSize.Micro] = 10,
        [VesselSize.Small] = 25,
        [VesselSize.Medium] = 50,
        [VesselSize.Large] = 100,
    };

    [DataField]
    public Dictionary<VesselSize, int> LaunchMunitionsCostBySize = new()
    {
        [VesselSize.Micro] = 5,
        [VesselSize.Small] = 15,
        [VesselSize.Medium] = 30,
        [VesselSize.Large] = 60,
    };

    [DataField]
    public int MaxStoredHulls = 8;

    [DataField]
    public List<StoredHullRecord> StoredHulls = new();
}
