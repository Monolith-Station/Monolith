using Content.Client._Mono.MonoCoins;
using Content.Client._NF.Bank.UI;
using Content.Shared._NF.Bank.BUI;
using Content.Shared._NF.Bank.Events;

namespace Content.Client.Cargo.BUI;

public sealed class BankATMMenuBoundUserInterface : BoundUserInterface
{
    [Dependency] private MonoCoinsManager _coins = default!;
    private BankATMMenu? _menu;

    public BankATMMenuBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey) {}

    protected override void Open()
    {
        base.Open();

        _menu = new BankATMMenu();
        _menu.Withdrawal.Requested += OnWithdraw;
        _menu.DepositRequest += OnDeposit;
        _menu.OnClose += Close;
        _coins.BalanceUpdated += _menu.SetSavings;
        _menu.SetDeposit(0);
        _menu.OpenCentered();
        if (PlayerManager.LocalEntity is { } actor && UiSystem.IsUiOpen(Owner, UiKey, actor))
            SendPredictedMessage(new BankATMStateRequest());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _menu != null)
        {
            _coins.BalanceUpdated -= _menu.SetSavings;
            _menu.Dispose();
            _menu = null;
        }
    }

    private void OnWithdraw(int amount)
    {
        SendMessage(new BankWithdrawMessage(amount));
    }

    private void OnDeposit()
    {
        SendMessage(new BankDepositMessage());
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is not BankATMMenuInterfaceState bankState)
            return;

        _menu?.SetBalance(bankState.Balance, bankState.Savings, bankState.Enabled);
        _menu?.SetDeposit(bankState.Deposit);
    }
}
