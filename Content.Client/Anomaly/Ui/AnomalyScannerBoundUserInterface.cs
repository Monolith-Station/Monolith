using Content.Shared.Anomaly;
using JetBrains.Annotations;
using Robust.Client.GameObjects;
// Mono Start
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
// Mono End

namespace Content.Client.Anomaly.Ui;

[UsedImplicitly]
public sealed class AnomalyScannerBoundUserInterface : BoundUserInterface
{
    private AnomalyScannerMenu? _menu;
    private PanelContainer? _surveyBackground; // Mono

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
        if (msg.WreckSurvey && _surveyBackground == null)
        {
            _surveyBackground = new PanelContainer { PanelOverride = new StyleBoxFlat { BackgroundColor = Color.Black } };
            _menu.ContentsContainer.AddChild(_surveyBackground);
            _surveyBackground.SetPositionFirst();
            if (!UiSystem.TryGetPosition(Owner, UiKey, out _))
                _menu.RecenterWindow(new(0.2f, 0.5f));
        }
        if (_surveyBackground != null)
            _surveyBackground.Visible = msg.WreckSurvey;
        // Mono End

        _menu.LastMessage = msg.Message;
        _menu.NextPulseTime = msg.NextPulseTime;
        _menu.UpdateMenu();
    }
}

