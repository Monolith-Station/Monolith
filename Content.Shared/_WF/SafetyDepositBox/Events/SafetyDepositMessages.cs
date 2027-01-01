using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._WF.SafetyDepositBox.Events;

/// <summary>
/// Message to purchase a new safety deposit box.
/// </summary>
[Serializable, NetSerializable]
public sealed class SafetyDepositPurchaseMessage : BoundUserInterfaceMessage
{
    public EntProtoId BoxProto;

    public SafetyDepositPurchaseMessage(EntProtoId boxProto)
    {
        BoxProto = boxProto;
    }
}

/// <summary>
/// Mono - Message to deposit a box into the console.
/// </summary>
[Serializable, NetSerializable]
public sealed class SafetyDepositDepositMessage(Guid boxId) : BoundUserInterfaceMessage
{
    public Guid BoxId = boxId;
}

/// <summary>
/// Message to withdraw a specific box from storage.
/// </summary>
[Serializable, NetSerializable]
public sealed class SafetyDepositWithdrawMessage : BoundUserInterfaceMessage
{
    public Guid BoxId;

    public SafetyDepositWithdrawMessage(Guid boxId)
    {
        BoxId = boxId;
    }
}

/// <summary>
/// Message to reclaim a lost box.
/// </summary>
[Serializable, NetSerializable]
public sealed class SafetyDepositReclaimMessage : BoundUserInterfaceMessage
{
    public Guid BoxId;

    public SafetyDepositReclaimMessage(Guid boxId)
    {
        BoxId = boxId;
    }
}
