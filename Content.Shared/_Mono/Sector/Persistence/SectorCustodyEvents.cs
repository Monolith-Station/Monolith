using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Persistence;

[Serializable, NetSerializable]
public sealed class CustodyStatusRequest : EntityEventArgs;

[Serializable, NetSerializable]
public sealed class CustodyStatus(Guid ticket, string? location, bool locked) : EntityEventArgs
{
    public Guid Ticket = ticket;
    public string? Location = location;
    public bool Locked = locked;
}

[Serializable, NetSerializable]
public sealed class CustodyChoice(Guid ticket, NetEntity station = default, string? job = null) : EntityEventArgs
{
    public Guid Ticket = ticket;
    public NetEntity Station = station;
    public string? Job = job;
}
