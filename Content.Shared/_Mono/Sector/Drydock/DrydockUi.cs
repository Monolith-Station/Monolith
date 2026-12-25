using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Drydock;

[Serializable, NetSerializable]
public enum DrydockUiKey : byte
{
    Key,
}

[Flags, Serializable, NetSerializable]
public enum DrydockSecurityAction : byte
{
    None = 0,
    Lock = 1,
    Arm = 2,
    Remove = 4,
    Break = 8,
}

[Serializable, NetSerializable]
public sealed class DrydockHullEntry
{
    public string Id = string.Empty;
    public string Name = string.Empty;
    public string VesselId = string.Empty;
    public string VesselName = string.Empty;
    public VesselSize Size;
    public float RepairProgress;
    public bool CanLaunch;
    public Guid Revision;
    public bool Legacy;
    public Guid? DestroyTicket;
    public bool CanManage;
    public bool CanRefit;
    public bool Expedite;
    public bool Personal;
    public DrydockSecurity Security;
    public DrydockSecurityAction SecurityActions;
    public ProtoId<CompanyPrototype>? DepositorCompany;
    public int PartsRemaining;
    public int LaunchCashCost;
    public string Status = string.Empty;
}

[Serializable, NetSerializable]
public sealed class DrydockUpdateMessage : BoundUserInterfaceMessage
{
    public string OutpostName = string.Empty;
    public ProtoId<CompanyPrototype>? Owner;
    public bool CanUse;
    public int StoredCount;
    public int MaxStored;
    public bool AllowPersonal;
    public int PersonalCount;
    public int MaxPersonal;
    public bool CanCompanyDeposit;
    public bool CanPersonalDeposit;
    public Dictionary<StrategicResource, int> Pools = new();
    public DrydockDepositTarget? DepositTarget;
    public string? HeldDeedName;
    public bool CanDeposit;
    public List<DrydockHullEntry> Hulls = new();
    public bool IsTargetIdPresent;
    public string AccessHint = string.Empty;
    public int CompanyLockCost;
    public int SelfDestructCost;
    public int BreakLockCost;
    public Dictionary<ProtoId<StackPrototype>, int>? BreakLockMaterials;
}

[Serializable, NetSerializable]
public sealed class DrydockLoadoutMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public List<StoredHardpoint> Hardpoints = [];
    public Guid Revision;
    public List<LoadTarget> Targets = [];
    public List<DrydockSupplyEntry> Supplies = [];
    public List<LoadChoice> Choices = [];
}

[Serializable, NetSerializable]
public sealed class DrydockRefitMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public Guid Revision;
    public string? StockId;
    public int? Slot;
    public string? PreviousGun;
    public string? Gun;
}

[Serializable, NetSerializable]
public sealed class DrydockSecurityMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public DrydockSecurityAction Action;
}

[Serializable, NetSerializable]
public record struct DrydockDepositTarget(NetEntity Deed, NetEntity Shuttle);

[Serializable, NetSerializable]
public sealed class DrydockDepositMessage : BoundUserInterfaceMessage
{
    public bool Personal;
    public DrydockDepositTarget Target;
}

[Serializable, NetSerializable]
public sealed class DrydockLaunchMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public int QuotedCash;
    public Guid Revision;
}

[Serializable, NetSerializable]
public sealed class DrydockDestroyMessage : BoundUserInterfaceMessage
{
    public string HullId = string.Empty;
    public Guid Ticket;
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
