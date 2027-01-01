using System.Globalization;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._NF.Bank.UI;

internal sealed class AtmWithdrawal
{
    private LineEdit _edit;
    private Button _button;
    private int _balance;

    public event Action<int>? Requested;

    public AtmWithdrawal(LineEdit edit, Button button)
    {
        _edit = edit;
        _button = button;
        _button.Disabled = true;
        _edit.OnTextChanged += _ => Refresh();
        _button.OnPressed += _ =>
        {
            if (TryGetAmount(out var amount))
                Requested?.Invoke(amount);
        };
    }

    public void SetBalance(int balance)
    {
        _balance = balance;
        Refresh();
    }

    private void Refresh() => _button.Disabled = !TryGetAmount(out _);

    private bool TryGetAmount(out int amount) =>
        int.TryParse(_edit.Text, NumberStyles.None, CultureInfo.InvariantCulture, out amount) &&
        amount > 0 && amount <= _balance;
}
