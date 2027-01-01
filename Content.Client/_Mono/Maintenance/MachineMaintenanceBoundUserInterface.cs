using Content.Shared._Mono.Maintenance;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Maintenance;

[UsedImplicitly]
public sealed class MachineMaintenanceBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private MachineMaintenanceWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<MachineMaintenanceWindow>();
        _window.OnPress += SendMessage;
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is MachineMaintenanceOpenState open)
            SendMessage(new MachineMaintenanceReadyMessage(open.Revision));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is MachineMaintenanceState maintenance)
            _window?.UpdateState(maintenance);
    }
}
