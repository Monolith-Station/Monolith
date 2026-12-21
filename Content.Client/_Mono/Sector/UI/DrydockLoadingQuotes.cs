using System.Linq;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._NF.Bank;

namespace Content.Client._Mono.Sector.UI;

public sealed partial class DrydockLoadingPanel
{
    private (string Hull, Guid Revision)? _pending;
    private bool _acceptResponse;
    private Guid _quote;

    private static string Cost(List<LoadCost> costs)
    {
        long cash = 0;
        long fee = 0;
        var resources = new Dictionary<StrategicResource, long>();
        foreach (var cost in costs)
        {
            cash += cost.Cash;
            fee += cost.Fee;
            foreach (var (resource, amount) in cost.Resources)
                resources[resource] = resources.GetValueOrDefault(resource) + amount;
        }

        var parts = new List<string>();
        foreach (var (resource, amount) in resources)
        {
            if (amount > 0)
                parts.Add(Loc.GetString("drydock-resource-charge", ("count", amount),
                    ("resource", Loc.GetString($"strategic-resource-{resource.ToString().ToLowerInvariant()}"))));
        }
        var money = BankSystemExtensions.ToSpesoString(cash + fee);
        if (fee > 0)
            parts.Add(Loc.GetString("drydock-fee", ("total", money), ("fee", BankSystemExtensions.ToSpesoString(fee))));
        else if (cash > 0 || parts.Count == 0)
            parts.Add(money);
        return string.Join(", ", parts);
    }

    private int Quantity => !AmountRow.Visible ? 1 : int.TryParse(Amount.Text, out var count) ? count : 0;

    private bool CanQuote() => _pending == null && _loadout is { Revision: var revision } && revision != Guid.Empty &&
        (ReactorControls.Visible ? _plan.Count > 0 : _choice != null && Quantity > 0 && Quantity <= _choice.Available);

    private void Notify(string text) => Status.Text = Status.ToolTip = text;

    public void CancelQuote()
    {
        _acceptResponse = false;
        _quote = Guid.Empty;
        ConfirmLoad.CancelConfirmation();
        RemoveSupply.CancelConfirmation();
        RemoveSupply.Disabled = _pending != null || _plan.Count > 0;
        RemoveSupply.ToolTip = _plan.Count > 0 ? Loc.GetString("drydock-unload-plan") : null;
        ConfirmLoad.Visible = Total.Visible = false;
        QuoteButton.Visible = HasTargets && (ReactorControls.Visible || _choice != null);
        QuoteButton.Disabled = !CanQuote();
        Notify(AmountRow.Visible && !ReactorControls.Visible && _choice != null && (Quantity <= 0 || Quantity > _choice.Available)
            ? Loc.GetString("drydock-quantity-range", ("max", _choice.Available))
            : string.Empty);
    }

    private static LoadRequest Request(LoadChoice choice, int quantity) =>
        new(choice.TargetId, choice.OfferId, choice.Source, quantity, choice.StockId);

    private void RequestQuote()
    {
        if (_loadout == null || !CanQuote())
            return;

        var requests = ReactorControls.Visible
            ? _plan.Values.Select(choice => Request(choice, 1)).ToList()
            : new List<LoadRequest> { Request(_choice!, Quantity) };
        _pending = (_loadout.HullId, _loadout.Revision);
        _acceptResponse = true;
        RemoveSupply.CancelConfirmation();
        RemoveSupply.Disabled = ApplyPreset.Disabled = QuoteButton.Disabled = true;
        Notify(Loc.GetString("drydock-checking"));
        OnQuote?.Invoke(new DrydockQuoteRequest
        {
            HullId = _loadout.HullId,
            Revision = _loadout.Revision,
            Requests = requests,
        });
    }

    public void ReceiveQuote(DrydockQuoteMessage message)
    {
        if (_pending != (message.HullId, message.Revision))
            return;

        _pending = null;
        RemoveSupply.Disabled = _plan.Count > 0;
        ApplyPreset.Disabled = false;
        QuoteButton.Disabled = !CanQuote();
        if (!_acceptResponse || _loadout == null || _loadout.HullId != message.HullId || _loadout.Revision != message.Revision)
            return;

        _acceptResponse = false;
        if (!string.IsNullOrEmpty(message.Error) || message.Quote == Guid.Empty || message.Costs.Count == 0)
        {
            if (message.Costs.Count > 0)
            {
                Total.Text = Loc.GetString("drydock-total", ("price", Cost(message.Costs)));
                Total.Visible = true;
            }
            Notify(!string.IsNullOrEmpty(message.Error) && Loc.TryGetString(message.Error, out var error)
                ? error : Loc.GetString("drydock-quote-failed"));
            return;
        }

        _quote = message.Quote;
        var count = ReactorControls.Visible ? _plan.Count : Quantity;
        Notify(Loc.GetString("drydock-stock-order", ("stock", message.Payer), ("count", count)));
        Total.Text = Loc.GetString("drydock-total", ("price", Cost(message.Costs)));
        QuoteButton.Visible = false;
        Total.Visible = ConfirmLoad.Visible = true;
    }

    private void Confirm()
    {
        if (_quote == Guid.Empty || _loadout == null || !CanQuote())
            return;

        var message = new DrydockConfirmMessage
        {
            HullId = _loadout.HullId,
            Revision = _loadout.Revision,
            Quote = _quote,
        };
        CancelQuote();
        QuoteButton.Disabled = true;
        OnConfirm?.Invoke(message);
    }
}
