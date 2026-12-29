using Content.Shared._NF.Bank.BUI;
using Content.Shared._NF.Bank.Events;

namespace Content.Client._NF.Bank.UI;

public sealed class BankATMWithdrawOnlyMenuBoundUserInterface : BoundUserInterface
{
    private WithdrawBankATMMenu? _menu;

    public BankATMWithdrawOnlyMenuBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey) {}

    protected override void Open()
    {
        base.Open();

        _menu = new WithdrawBankATMMenu();
        _menu.Withdrawal.Requested += OnWithdraw;
        _menu.OnClose += Close;
        _menu.OpenCentered();
        if (PlayerManager.LocalEntity is { } actor && UiSystem.IsUiOpen(Owner, UiKey, actor))
            SendPredictedMessage(new BankATMStateRequest());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _menu?.Dispose();
        }
    }

    private void OnWithdraw(int amount)
    {
        SendMessage(new BankWithdrawMessage(amount));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is not BankATMMenuInterfaceState bankState)
            return;

        _menu?.SetBalance(bankState.Enabled ? bankState.Balance : 0);
    }
}
