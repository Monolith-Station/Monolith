using Content.Shared._Mono.Sector;
using Content.Shared._Mono.Sector.UI;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

public sealed class StrategicMaterialStorageBoundUserInterface(EntityUid owner, Enum uiKey)
    : BoundUserInterface(owner, uiKey)
{
    private StrategicMaterialStorageWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<StrategicMaterialStorageWindow>();
        _window.OnWithdraw += (id, amount) =>
            SendMessage(new StrategicMaterialWithdrawMessage { MaterialId = id, Amount = amount });
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is StrategicMaterialStorageBoundUserInterfaceState s)
            _window?.UpdateState(s);
    }
}
