using Content.Client.UserInterface.Controls;
using Content.Shared._Mono.Salvage;
using Content.Shared._NF.Bank;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._Mono.Salvage;

public sealed class WreckSurveyBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private FancyWindow? _window;
    private BoxContainer _list = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, Margin = new Thickness(5) };

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindowCenteredLeft<FancyWindow>();
        _window.Title = Loc.GetString("wreck-survey-title");
        _window.MinSize = new(422, 0);
        _window.Resizable = false;
        _window.ContentsContainer.AddChild(_list);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (_window == null || state is not WreckSurveyState survey)
            return;

        _list.RemoveAllChildren();
        if (survey.Leads.Count == 0)
            _list.AddChild(new Label { Text = Loc.GetString("wreck-survey-no-signals"), Margin = new Thickness(6) });
        foreach (var lead in survey.Leads)
            AddLead(lead);
    }

    private void AddLead(WreckSurveyLead lead)
    {
        var panel = new PanelContainer
        {
            PanelOverride = new StyleBoxFlat
            {
                BackgroundColor = Color.FromHex("#141918"),
                BorderColor = Color.FromHex("#37946e"),
                BorderThickness = new Thickness(3, 0, 0, 0),
            },
        };
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, Margin = new Thickness(9, 5) };
        var ship = new BoxContainer { SeparationOverride = 8 };
        ship.AddChild(new Label { Text = lead.Hull, StyleClasses = { "LabelKeyText" } });
        ship.AddChild(new Label { Text = lead.Signal, HorizontalExpand = true });
        ship.AddChild(new Label { Text = BankSystemExtensions.ToSpesoString(lead.Reward), FontColorOverride = Color.FromHex("#90d9b9") });
        body.AddChild(ship);
        var fix = new BoxContainer { SeparationOverride = 12 };
        fix.AddChild(new Label { Text = lead.Sector });
        fix.AddChild(new Label { Text = lead.Coordinates, HorizontalExpand = true });
        var log = new Button { Text = Loc.GetString("wreck-survey-save"), StyleClasses = { "ButtonSquare" } };
        log.OnPressed += _ => SendMessage(new WreckSurveyFixRequest(lead.Recorder));
        fix.AddChild(log);
        body.AddChild(fix);
        var gear = new BoxContainer { SeparationOverride = 8 };
        gear.AddChild(new Label
        {
            Text = Loc.GetString(lead.Anomaly ? "wreck-survey-anomaly" : "wreck-survey-flight"),
            StyleClasses = { "LabelKeyText" },
        });
        gear.AddChild(new Label { Text = Loc.GetString(lead.Anomaly ? "wreck-survey-scanner" : "wreck-survey-tools") });
        body.AddChild(gear);
        panel.AddChild(body);
        _list.AddChild(panel);
    }
}
