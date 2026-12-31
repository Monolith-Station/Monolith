using Content.Shared._Mono.Power;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Power;

public sealed class PlasmaTurbineBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PlasmaTurbineWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PlasmaTurbineWindow>();
        _window.OnSetRunning += running => SendMessage(new PlasmaTurbineSetRunningMessage(running));
        _window.OnSetRpm += rpm => SendMessage(new PlasmaTurbineSetRpmMessage(rpm));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is PlasmaTurbineUiState turbine)
            _window?.UpdateReadout(turbine.Readout);
    }
}
