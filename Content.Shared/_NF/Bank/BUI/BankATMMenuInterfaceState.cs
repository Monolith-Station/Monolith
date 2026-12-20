using Robust.Shared.Serialization;

namespace Content.Shared._NF.Bank.BUI;

[NetSerializable, Serializable]
public sealed class BankATMStateRequest : BoundUserInterfaceMessage;

[NetSerializable, Serializable]
public sealed class BankATMMenuInterfaceState : BoundUserInterfaceMessage
{
    /// <summary>
    /// bank balance of the character using the atm
    /// </summary>
    public int Balance;

    /// <summary>
    /// Savings of the player using the ATM.
    /// </summary>
    public long Savings;

    /// <summary>
    /// are the buttons enabled
    /// </summary>
    public bool Enabled;

    /// <summary>
    /// Deposit after ATM fees, or a negative value for invalid cash.
    /// </summary>
    public int Deposit;

    public BankATMMenuInterfaceState(int balance, long savings, bool enabled, int deposit)
    {
        Balance = balance;
        Savings = savings;
        Enabled = enabled;
        Deposit = deposit;
    }
}
