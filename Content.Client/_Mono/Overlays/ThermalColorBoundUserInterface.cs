using Content.Shared._Mono.Overlays;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Overlays;

public sealed class ThermalColorBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private ThermalColorWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<ThermalColorWindow>();
        _window.OnApply += (color, blackHot) => SendMessage(new SetThermalColorMessage(color, blackHot));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is ThermalColorUiState color)
            _window?.SetColor(color.Color, color.BlackHot);
    }
}
