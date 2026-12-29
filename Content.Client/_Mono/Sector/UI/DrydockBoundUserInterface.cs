using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Containers.ItemSlots;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

public sealed class DrydockBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DrydockWindow? _window;
    private DrydockRefitWindow? _refit;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<DrydockWindow>();
        _window.OnDeposit += (personal, target) => SendMessage(new DrydockDepositMessage { Personal = personal, Target = target });
        _window.OnLaunch += (id, cost, revision) =>
            SendMessage(new DrydockLaunchMessage { HullId = id, QuotedCash = cost, Revision = revision });
        _window.OnDestroyShip += (id, ticket) => SendMessage(new DrydockDestroyMessage { HullId = id, Ticket = ticket });
        _window.OnRename += (id, name) => SendMessage(new DrydockRenameMessage { HullId = id, Name = name });
        _window.TargetIdButton.OnPressed += _ => SendMessage(new ItemSlotButtonPressedEvent("DrydockConsole-targetId"));
        _window.OnSecurity += (id, action) => SendMessage(new DrydockSecurityMessage { HullId = id, Action = action });
        _window.OnRefit += OpenRefit;
        _window.OnExpedite += (id, enabled) =>
            SendMessage(new DrydockExpediteMessage { HullId = id, Enabled = enabled });
    }

    private void OpenRefit(DrydockHullEntry hull)
    {
        if (_refit == null)
        {
            _refit = this.CreateDisposableControl<DrydockRefitWindow>();
            _refit.OnRefit += message => SendMessage(message);
            _refit.Supplies.OnQuote += message => SendMessage(message);
            _refit.Supplies.OnConfirm += message => SendMessage(message);
            _refit.Supplies.OnUnload += message => SendMessage(message);
        }

        _refit.OpenHull(hull);
        SendMessage(new DrydockRefitMessage { HullId = hull.Id });
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is DrydockUpdateMessage state)
        {
            _window?.UpdateState(state);
            if (_refit is { IsOpen: true } refit && !state.Hulls.Exists(h => h.Id == refit.HullId && h.CanRefit))
                refit.Close();
        }
        else if (message is DrydockLoadoutMessage loadout)
            _refit?.UpdateLoadout(loadout);
        else if (message is DrydockQuoteMessage quote)
            _refit?.Supplies.ReceiveQuote(quote);
    }
}
