using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Containers.ItemSlots;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

public sealed class DrydockBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private DrydockWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<DrydockWindow>();
        _window.OnDeposit += personal => SendMessage(new DrydockDepositMessage { Personal = personal });
        _window.OnLaunch += id => SendMessage(new DrydockLaunchMessage { HullId = id });
        _window.OnRename += (id, name) => SendMessage(new DrydockRenameMessage { HullId = id, Name = name });
        _window.TargetIdButton.OnPressed += _ => SendMessage(new ItemSlotButtonPressedEvent("DrydockConsole-targetId"));
        _window.OnExpedite += (id, enabled) =>
            SendMessage(new DrydockExpediteMessage { HullId = id, Enabled = enabled });
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is DrydockBoundUserInterfaceState s)
            _window?.UpdateState(s);
    }
}
