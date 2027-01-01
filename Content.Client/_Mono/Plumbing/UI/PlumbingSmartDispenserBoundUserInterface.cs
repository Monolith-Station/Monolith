using Content.Shared._Mono.Plumbing;
using Content.Shared.Chemistry;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Plumbing.UI;

[UsedImplicitly]
public sealed class PlumbingSmartDispenserBoundUserInterface(EntityUid owner, Enum key) : BoundUserInterface(owner, key)
{
    private PlumbingSmartDispenserWindow? _window;
    private ReagentDispenserDispenseAmount _amount = ReagentDispenserDispenseAmount.U10;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PlumbingSmartDispenserWindow>();
        _window.OnDispense += (id, binding) => SendMessage(new PlumbingDispenseMessage(id, _amount, binding));
        _window.OnClear += revision => SendMessage(new PlumbingClearMessage(revision));
        _window.AmountGrid.OnButtonPressed += value => _amount = new ReagentDispenserSetDispenseAmountMessage(value).ReagentDispenserDispenseAmount;
        SendMessage(new PlumbingRequestContainerMessage());
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is PlumbingContainerMessage container)
            _window?.SetContainer(container);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is PlumbingSmartDispenserState stock)
            _window?.SetStock(stock);
    }
}
