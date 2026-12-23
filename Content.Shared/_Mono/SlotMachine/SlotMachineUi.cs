using Robust.Shared.Serialization;

namespace Content.Shared._Mono.SlotMachine;

[Serializable, NetSerializable]
public enum SlotMachineUiKey : byte
{
    Key,
    Reserve
}

[Serializable, NetSerializable]
public enum SlotReserveAction : byte
{
    Refresh,
    Register,
    Deposit,
    Withdraw,
}

[Serializable, NetSerializable]
public sealed class SlotReserveRequest(SlotReserveAction action, Guid ticket, int amount = 0) : BoundUserInterfaceMessage
{
    public SlotReserveAction Action = action;
    public Guid Ticket = ticket;
    public int Amount = amount;
}

[Serializable, NetSerializable]
public sealed class SlotReserveView(Guid ticket, bool registered, int balance, int held) : BoundUserInterfaceMessage
{
    public Guid Ticket = ticket;
    public bool Registered = registered;
    public int Balance = balance;
    public int Held = held;
}

[Serializable, NetSerializable]
public enum SlotMachineVisuals : byte
{
    Spinning
}

[Serializable, NetSerializable]
public sealed class SlotMachineSpinMessage(int bet, uint revision) : BoundUserInterfaceMessage
{
    public int Bet = bet;
    public uint Revision = revision;
}

[Serializable, NetSerializable]
public sealed class SlotMachineState(int balance, int[] bets, uint revision) : BoundUserInterfaceState
{
    public uint Revision = revision;
    public int Balance = balance;
    public int[] Bets = bets;
    public byte Available;
    public bool Setup;
    public int Bet;
    public int Payout;
    public bool Jackpot;
    public int[] Reels = [];
    public TimeSpan EndsAt;
}
