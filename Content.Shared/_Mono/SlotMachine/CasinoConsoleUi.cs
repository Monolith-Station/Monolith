using Robust.Shared.Serialization;

namespace Content.Shared._Mono.SlotMachine;

[Serializable, NetSerializable]
public enum CasinoConsoleUiKey : byte
{
    Key
}

[Serializable, NetSerializable]
public record struct CasinoCabinet(string? Address, byte Mask, bool Busy, bool Managed, bool Active);

[Serializable, NetSerializable]
public record struct CasinoPolicy(bool Separate, int Target, int HourlyIn, int HourlyOut);

[Serializable, NetSerializable]
public sealed class CasinoConsoleOpenState : BoundUserInterfaceState;

[Serializable, NetSerializable]
public sealed class CasinoPageMessage : BoundUserInterfaceMessage
{
    public const int PageSize = 6;

    public Guid Revision;
    public bool Refreshed;
    public int Page;
    public int Pages;
    public int Treasury;
    public int House;
    public CasinoPolicy Policy;
    public int[] Bets = [];
    public CasinoCabinet[] Cabinets = [];
}

[Serializable, NetSerializable]
public sealed class CasinoRefreshMessage(Guid revision, int delta) : BoundUserInterfaceMessage
{
    public Guid Revision = revision;
    public int Delta = delta;
}

[Serializable, NetSerializable]
public sealed class CasinoApplyMessage(Guid revision, int index, byte mask, bool managed) : BoundUserInterfaceMessage
{
    public Guid Revision = revision;
    public int Index = index;
    public byte Mask = mask;
    public bool Managed = managed;
}

[Serializable, NetSerializable]
public sealed class CasinoPolicyMessage(Guid revision, CasinoPolicy policy) : BoundUserInterfaceMessage
{
    public Guid Revision = revision;
    public CasinoPolicy Policy = policy;
}

[Serializable, NetSerializable]
public sealed class CasinoTransferMessage(Guid revision, bool toHouse, int amount) : BoundUserInterfaceMessage
{
    public Guid Revision = revision;
    public bool ToHouse = toHouse;
    public int Amount = amount;
}
