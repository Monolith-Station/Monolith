using Content.Shared._Mono.Drill;
using Content.Shared.Shuttles.Components;
using Robust.Client.Player;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleConsoleWindow
{
    [Dependency] private IPlayerManager _players = default!;

    internal void EnableSurvey(Action<SurveyRequest> request)
    {
        Spectrometer.Setup(request, (survey, index) =>
        {
            NavContainer.PlotSeam(survey, index);
            if (survey == null)
                return;

            NavModeButton.Pressed = true;
            SwitchMode(ShuttleConsoleMode.Nav);
        });
    }

    internal void ShowSurvey(SurveyUpdate survey) => Spectrometer.ShowSurvey(survey);

    private void CheckSurveyPilot()
    {
        if (Spectrometer.HasSurvey &&
            (!_entManager.TryGetComponent<PilotComponent>(_players.LocalEntity, out var pilot) || !NavContainer.Piloting(pilot)))
            Spectrometer.ShowSurvey(new SurveyReadout { Status = SurveyStatus.Offline });
    }
}

public sealed partial class NavScreen
{
    internal bool Piloting(PilotComponent pilot) => pilot.Console != null && pilot.Console == _consoleEntity;
    internal void PlotSeam(SurveyReadout? survey, int index) => NavRadar.PlotSeam(survey, index);
}
