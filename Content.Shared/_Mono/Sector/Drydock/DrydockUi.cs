using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Drydock;

[Serializable, NetSerializable]
public enum DrydockUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class DrydockHullEntry
{
    public string Id = string.Empty;
    public string Name = string.Empty;
    public string VesselId = string.Empty;
    public string VesselName = string.Empty;
    public VesselSize Size;
    public float Durability;
    public float RepairProgress;
    public bool CanLaunch;
    public bool CanManage;
    public bool Expedite;
    public bool Personal;
    public int LaunchFuelCost;
    public int LaunchMunitionsCost;
    public int PartsRemaining;
    public int LaunchCashCost;
    public string Status = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockBoundUserInterfaceState : BoundUserInterfaceState
{
    public string OutpostName = string.Empty;
    public string? OwnerName;
    public ProtoId<CompanyPrototype>? Owner;
    public bool IsOwner;
    public bool CanUse;
    public int StoredCount;
    public int MaxStored;
    public bool AllowPersonal;
    public int PersonalCount;
    public int MaxPersonal;
    public bool CanCompanyDeposit;
    public bool CanPersonalDeposit;
    public Dictionary<StrategicResource, int> Pools = new();
    public string? HeldDeedName;
    public bool CanDeposit;
    public List<DrydockHullEntry> Hulls = new();
    public bool IsTargetIdPresent;
    public string AccessHint = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockDepositMessage : BoundUserInterfaceMessage
{
    public bool Personal;
}

[Serializable, NetSerializable]
public sealed class DrydockLaunchMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockRenameMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public string Name = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockExpediteMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public bool Enabled;
}
