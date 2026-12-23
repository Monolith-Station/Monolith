using Content.Shared._Mono.Sector.UI;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

public sealed class StrategicStockpileBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private StrategicStockpileWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<StrategicStockpileWindow>();
        _window.OnBuy += (offerId, cost) =>
            SendMessage(new StrategicStockpileBuyMessage { OfferId = offerId, ExpectedCashCost = cost });
        _window.OnWithdraw += amount =>
            SendMessage(new StrategicStockpileWithdrawMessage { Amount = amount });
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is StrategicStockpileBoundUserInterfaceState s)
            _window?.UpdateState(s);
    }
}
