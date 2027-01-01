using Content.Client.Eui;
using Content.Shared._Mono.Administration;
using Content.Shared.Eui;
using JetBrains.Annotations;

namespace Content.Client._Mono.Administration;

[UsedImplicitly]
public sealed class EconomyAdminEui : BaseEui
{
    private EconomyAdminWindow _window = new();

    public EconomyAdminEui()
    {
        _window.Request += SendMessage;
        _window.OnClose += OnWindowClose;
    }

    public override void Opened() => _window.OpenCentered();

    public override void HandleState(EuiStateBase state)
    {
        if (state is EconomyAdminState economy)
            _window.Apply(economy);
    }

    public override void Closed()
    {
        _window.OnClose -= OnWindowClose;
        _window.Request -= SendMessage;
        _window.Close();
    }

    private void OnWindowClose() => SendMessage(new CloseEuiMessage());
}
