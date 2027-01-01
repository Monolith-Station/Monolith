using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._NF.CryoSleep;

[Serializable, NetSerializable]
public enum AcceptCryoUiButton
{
    Deny,
    Accept,
    Persist,
}

[Serializable, NetSerializable]
public sealed class CryoSleepState(bool canPersist, bool bed, string? unavailableReason) : EuiStateBase
{
    public bool CanPersist = canPersist;
    public bool Bed = bed;
    public string? UnavailableReason = unavailableReason;
}

[Serializable, NetSerializable]
public sealed class AcceptCryoChoiceMessage : EuiMessageBase
{
    public readonly AcceptCryoUiButton Button;

    public AcceptCryoChoiceMessage(AcceptCryoUiButton button)
    {
        Button = button;
    }
}
