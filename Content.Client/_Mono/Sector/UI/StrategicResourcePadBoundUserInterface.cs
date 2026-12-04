using Content.Shared._Mono.Sector.UI;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Sector.UI;

[UsedImplicitly]
public sealed class StrategicResourcePadBoundUserInterface(EntityUid owner, Enum uiKey)
    : BoundUserInterface(owner, uiKey)
{
    private StrategicResourcePadWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<StrategicResourcePadWindow>();
        _window.OnAppraise += () => SendMessage(new StrategicResourcePadAppraiseMessage());
        _window.OnSell += () => SendMessage(new StrategicResourcePadSellMessage());
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is StrategicResourcePadBoundUserInterfaceState s)
            _window?.UpdateState(s);
    }
}
