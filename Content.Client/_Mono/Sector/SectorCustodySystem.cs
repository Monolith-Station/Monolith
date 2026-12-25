using Content.Shared._Mono.Sector.Persistence;

namespace Content.Client._Mono.Sector;

public sealed partial class SectorCustodySystem : EntitySystem
{
    public event Action<CustodyStatus>? StatusChanged;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<CustodyStatus>(status => StatusChanged?.Invoke(status));
    }

    public void Request() => RaiseNetworkEvent(new CustodyStatusRequest());

    public void Choose(Guid ticket, NetEntity station = default, string? job = null) =>
        RaiseNetworkEvent(new CustodyChoice(ticket, station, job));
}
