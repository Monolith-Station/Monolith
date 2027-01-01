using Content.Client.UserInterface.Controls;
using Content.Shared._Mono.SafetyDepositBox; // Mono
using Content.Shared._WF.SafetyDepositBox.BUI;
using Content.Shared._WF.SafetyDepositBox.Events;
using Robust.Client.UserInterface;
using Robust.Shared.Prototypes;

namespace Content.Client._WF.SafetyDepositBox;

public sealed class SafetyDepositConsoleBoundUserInterface : BoundUserInterface
{
    [ViewVariables]
    private SafetyDepositConsoleWindow? _window;
    private SafetyDepositConsoleState? _state; // Mono

    public SafetyDepositConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        // Mono
        if (_window != null)
            return;

        _window = this.CreateWindow<SafetyDepositConsoleWindow>();
        _window.Title = Loc.GetString("safety-deposit-console-title");
        _window.OnPurchasePressed += OnPurchasePressed;
        _window.OnDepositPressed += OnDepositPressed;
        _window.OnWithdrawPressed += OnWithdrawPressed;
        _window.OnRecoverPressed += OnRecoverPressed; // Mono
        _window.OnReclaimPressed += OnReclaimPressed;
        // Mono
        if (_state != null)
            _window.UpdateState(_state);
    }

    private void OnPurchasePressed(EntProtoId boxSize)
    {
        SendMessage(new SafetyDepositPurchaseMessage(boxSize));
    }

    private void OnDepositPressed()
    {
        // Mono
        if (_state?.BoxInSlot is { } box)
            SendMessage(new SafetyDepositDepositMessage(box.BoxId));
    }

    private void OnWithdrawPressed(Guid boxId)
    {
        SendMessage(new SafetyDepositWithdrawMessage(boxId));
    }

    // Mono
    private void OnRecoverPressed(Guid boxId, Guid token)
    {
        SendMessage(new SafetyDepositRecoverMessage(boxId, token));
    }

    private void OnReclaimPressed(Guid boxId)
    {
        SendMessage(new SafetyDepositReclaimMessage(boxId));
    }

    // Mono
    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        // Mono Start
        if (message is SafetyDepositRecoveryOfferedMessage offer)
        {
            _window?.OfferRecovery(offer.BoxId, offer.Token);
            if (_state != null)
                _window?.UpdateState(_state);
            return;
        }
        // Mono End
        if (message is not SafetyDepositConsoleState state)
            return;

        _state = state;
        _window?.UpdateState(state);
    }
}
