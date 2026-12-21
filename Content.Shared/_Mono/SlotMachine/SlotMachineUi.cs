using Robust.Shared.Serialization;

namespace Content.Shared._Mono.SlotMachine;

[Serializable, NetSerializable]
public enum SlotMachineUiKey : byte
{
    Key
}

[Serializable, NetSerializable]
public enum SlotMachineVisuals : byte
{
    Spinning
}

[Serializable, NetSerializable]
public sealed class SlotMachineSpinMessage(int bet) : BoundUserInterfaceMessage
{
    public int Bet = bet;
}

[Serializable, NetSerializable]
public sealed class SlotMachineState(int balance) : BoundUserInterfaceState
{
    public int Balance = balance;
    public int Bet;
    public int Payout;
    public bool Jackpot;
    public int[] Reels = [];
    public TimeSpan EndsAt;
}
