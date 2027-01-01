using Robust.Shared.Serialization;

namespace Content.Shared._Mono.VendingMachine;

[Serializable, NetSerializable]
public sealed class AddEntryConfirmationMessage : BoundUserInterfaceMessage
{
    public int CashAmount;

    public AddEntryConfirmationMessage(int cashAmount)
    {
        CashAmount = cashAmount;
    }
}

[Serializable, NetSerializable]
public enum VendingMachineAddEntryUiKey : byte
{
    Key
}
