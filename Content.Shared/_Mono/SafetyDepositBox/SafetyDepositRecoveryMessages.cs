using Robust.Shared.Serialization;

namespace Content.Shared._Mono.SafetyDepositBox;

[Serializable, NetSerializable]
public sealed class SafetyDepositRecoveryOfferedMessage(Guid boxId, Guid token) : BoundUserInterfaceMessage
{
    public Guid BoxId = boxId;
    public Guid Token = token;
}

[Serializable, NetSerializable]
public sealed class SafetyDepositRecoverMessage(Guid boxId, Guid token) : BoundUserInterfaceMessage
{
    public Guid BoxId = boxId;
    public Guid Token = token;
}
