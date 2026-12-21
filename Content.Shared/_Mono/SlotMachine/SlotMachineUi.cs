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
    public int Bet;
    public int Payout;
    public bool Jackpot;
    public int[] Reels = [];
    public TimeSpan EndsAt;
}
