using Content.Shared._Mono.Sector.UI;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

[UsedImplicitly]
public sealed class StrategicResourcePadBoundUserInterface(EntityUid owner, Enum uiKey)
    : BoundUserInterface(owner, uiKey)
{
    private StrategicResourcePadWindow? _window;
    private Guid _gunRevision;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<StrategicResourcePadWindow>();
        _window.OnAppraise += () => SendMessage(new StrategicResourcePadAppraiseMessage());
        _window.OnSell += donate => SendMessage(new StrategicResourcePadSellMessage { Donate = donate });
        _window.OnGunTransfer += (personal, withdraw) =>
            SendMessage(new StrategicGunTransferMessage { Revision = _gunRevision, Personal = personal, Withdraw = withdraw });
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is StrategicGunStockMessage stock)
        {
            _gunRevision = stock.Revision;
            _window?.UpdateGuns(stock);
        }
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is StrategicResourcePadBoundUserInterfaceState s)
            _window?.UpdateState(s);
    }
}
