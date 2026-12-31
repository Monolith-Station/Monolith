using Content.Shared._Mono.Sandbox;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sandbox;

public sealed class SandboxPlannerBoundUserInterface(EntityUid owner, Enum key) : BoundUserInterface(owner, key)
{
    private SandboxPlannerWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<SandboxPlannerWindow>();
        _window.OnRequest += SendMessage;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage state)
    {
        base.ReceiveMessage(state);
        if (state is SandboxState update)
            _window?.Refresh(update);
    }
}
