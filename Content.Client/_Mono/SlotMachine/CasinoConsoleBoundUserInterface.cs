using Content.Shared._Mono.SlotMachine;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.SlotMachine;

public sealed class CasinoConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private CasinoConsoleWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<CasinoConsoleWindow>();
        _window.OnRequest += SendMessage;
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is CasinoConsoleOpenState)
            SendMessage(new CasinoRefreshMessage(Guid.Empty, 0));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is CasinoPageMessage page)
            _window?.ShowPage(page);
    }
}
