using Content.Shared.Anomaly;
using JetBrains.Annotations;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface; // Mono

namespace Content.Client.Anomaly.Ui;

[UsedImplicitly]
public sealed class AnomalyScannerBoundUserInterface : BoundUserInterface
{
    private AnomalyScannerMenu? _menu;
    private bool _surveyPositioned; // Mono

    public AnomalyScannerBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {

    }

    protected override void Open()
    {
        base.Open();

        _menu ??= this.CreateWindow<AnomalyScannerMenu>(); // Mono
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (state is not AnomalyScannerUserInterfaceState msg)
            return;

        if (_menu == null)
            return;

        // Mono Start
        if (msg.WreckSurvey && !_surveyPositioned)
        {
            _surveyPositioned = true;
            if (!UiSystem.TryGetPosition(Owner, UiKey, out _))
                _menu.RecenterWindow(new(0.2f, 0.5f));
        }
        // Mono End

        _menu.LastMessage = msg.Message;
        _menu.NextPulseTime = msg.NextPulseTime;
        _menu.UpdateMenu();
    }
}

