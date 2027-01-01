using Content.Client._NF.Atmos.UI;
using Content.Shared._NF.Atmos.BUI;
using Content.Shared._NF.Atmos.Events;
using Robust.Client.UserInterface;

namespace Content.Client._NF.Atmos.BUI;

public sealed class GasSaleConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    [ViewVariables]
    private GasSaleMenu? _menu;

    protected override void Open()
    {
        base.Open();

        _menu = this.CreateWindow<GasSaleMenu>();
        _menu.RefreshRequested += OnRefresh;
        _menu.SellRequested += OnSell;
        _menu.SetEnabled(false);
        OnRefresh();
    }

    private void OnRefresh()
    {
        SendMessage(new GasSaleRefreshMessage());
    }

    private void OnSell()
    {
        SendMessage(new GasSaleSellMessage());
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);

        if (message is not GasSaleConsoleBoundUserInterfaceState gasState)
            return;

        _menu?.SetEnabled(gasState.Enabled, gasState.Discount);
        _menu?.SetMixture(gasState.Mixture, gasState.Appraisal);
    }
}
