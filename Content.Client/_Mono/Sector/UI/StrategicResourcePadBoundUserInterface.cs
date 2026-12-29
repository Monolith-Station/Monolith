using Content.Client.UserInterface.Controls;
using Content.Shared._Mono.Sector.UI;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

[UsedImplicitly]
public sealed class StrategicResourcePadBoundUserInterface(EntityUid owner, Enum uiKey)
    : BoundUserInterface(owner, uiKey)
{
    private StrategicResourcePadWindow? _window;
    private FancyWindow? _deposit;
    private FancyWindow? _withdraw;
    private Guid _gunRevision;
    private Guid _request;
    private bool _requestWithdraw;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<StrategicResourcePadWindow>();
        _window.OnAppraise += () => SendMessage(new StrategicResourcePadAppraiseMessage());
        _window.OnSell += donate => SendMessage(new StrategicResourcePadSellMessage { Donate = donate });
        _window.OnCompanySupplies += withdraw =>
        {
            if (_gunRevision == Guid.Empty || _request != Guid.Empty && _requestWithdraw == withdraw)
                return;
            _request = Guid.NewGuid();
            _requestWithdraw = withdraw;
            SendMessage(new StrategicCompanySuppliesRequest { Revision = _gunRevision, Request = _request, Withdraw = withdraw });
        };
        _window.OnCancelSupplies += () => _request = Guid.Empty;
        _window.OnCompanyClosed += (revision, ticket) =>
        {
            if (revision != Guid.Empty && _gunRevision == revision && _window.IsOpen)
                SendMessage(new StrategicCompanySuppliesClosed { Ticket = ticket });
        };
        _window.OnSupplyTransfer += message =>
        {
            if (message.Revision == Guid.Empty || message.Revision != _gunRevision)
                return;
            _gunRevision = _request = Guid.Empty;
            _window.InvalidateCompanyView();
            SendMessage(message);
        };
        _window.OnGunTransfer += (personal, withdraw) =>
        {
            if (_gunRevision == Guid.Empty)
                return;
            var revision = _gunRevision;
            _gunRevision = _request = Guid.Empty;
            _window.InvalidateCompanyView();
            SendMessage(new StrategicGunTransferMessage { Revision = revision, Personal = personal, Withdraw = withdraw });
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _gunRevision = _request = Guid.Empty;
            if (_window is { IsOpen: true, Disposed: false })
                _window.ResetStock();
        }
        base.Dispose(disposing);
    }

    private FancyWindow CreateSupplyWindow()
    {
        var window = this.CreateDisposableControl<FancyWindow>();
        window.Resizable = false;
        window.SetSize = new(460, 300);
        window.OnClose += window.ContentsContainer.RemoveAllChildren;
        return window;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is StrategicGunStockMessage stock)
        {
            if (stock.Revision != Guid.Empty && stock.Revision == _gunRevision)
                return;
            _request = Guid.Empty;
            _gunRevision = stock.Revision;
            _window?.UpdateGuns(stock);
        }
        else if (message is StrategicCompanySuppliesView view && view.Ticket != Guid.Empty &&
                 view.Revision == _gunRevision && _window is { IsOpen: true } window)
        {
            if (_request != Guid.Empty && view.Request == _request && view.Withdraw == _requestWithdraw)
            {
                _request = Guid.Empty;
                var child = view.Withdraw ? (_withdraw ??= CreateSupplyWindow()) : (_deposit ??= CreateSupplyWindow());
                if (window.OpenCompanySupplies(child, view))
                    return;
            }
            if (!window.HasCompanyTicket(view.Ticket))
                SendMessage(new StrategicCompanySuppliesClosed { Ticket = view.Ticket });
        }
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is not StrategicResourcePadBoundUserInterfaceState s)
            return;
        if (s.Resources == null)
        {
            _gunRevision = _request = Guid.Empty;
            _window?.UpdateGuns(new StrategicGunStockMessage());
        }
        _window?.UpdateState(s);
    }
}
