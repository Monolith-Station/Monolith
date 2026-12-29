using Content.Shared._Mono.Company;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Drydock;

[Serializable, NetSerializable]
public enum DrydockSecurity : byte
{
    None,
    Company,
    SelfDestruct,
}

[DataDefinition]
[Serializable, NetSerializable]
public sealed partial class StoredHullRecord
{
    [DataField]
    public string Id = Guid.NewGuid().ToString("N");

    [DataField]
    public ProtoId<VesselPrototype> Vessel;

    [DataField]
    public string CustomName = string.Empty;

    [DataField]
    public float Durability = 1f;

    [DataField]
    public float RepairProgress = 1f;

    [DataField]
    public int PartsCostFull;

    [DataField]
    public float PartsSpent;

    [DataField]
    public bool Expedite;

    [DataField]
    public string? OwnerCkey;

    [DataField]
    public bool Personal;

    [DataField]
    public ProtoId<CompanyPrototype>? DepositorCompany;

    [DataField]
    public DrydockSecurity Security;

    [DataField]
    public int RoundsStored;

    [DataField]
    public bool StoredFromPreviousRound;

    [DataField]
    public string? RepairDataSnapshot;

    [NonSerialized]
    public EntityUid? LiveGridUid;

    [DataField]
    public int AccruedUpkeepParts;

    [DataField]
    public int PartsBaseline;

    [DataField]
    public List<StoredHardpoint> Hardpoints = [];
}
