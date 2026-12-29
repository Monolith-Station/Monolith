using Content.Shared._NF.CryoSleep;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Localization;
using static Robust.Client.UserInterface.Controls.BoxContainer;

namespace Content.Client._NF.CryoSleep;

public sealed class AcceptCryoWindow : DefaultWindow
{
    public Button DenyButton { get; } = new() { Text = Loc.GetString("accept-cryo-window-deny-button") };
    public Button AcceptButton { get; } = new() { Visible = false };
    public Button PersistButton { get; } = new() { Text = Loc.GetString("strategic-sleep"), Visible = false };
    private Label _prompt = new() { Visible = false };
    private Label _storageWarning = new() { Visible = false };

    public AcceptCryoWindow()
    {
        Title = Loc.GetString("accept-cryo-window-title");
        Contents.AddChild(new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            SeparationOverride = 6,
            Children =
            {
                _prompt,
                _storageWarning,
                new BoxContainer
                {
                    Orientation = LayoutOrientation.Horizontal,
                    Align = AlignMode.Center,
                    SeparationOverride = 6,
                    Children = { AcceptButton, PersistButton, DenyButton },
                },
            },
        });
    }

    public void ShowOptions(CryoSleepState state)
    {
        Title = Loc.GetString(state.Bed ? "strategic-sleep-bed-title" : "accept-cryo-window-title");
        _prompt.Visible = !state.Bed;
        _prompt.Text = Loc.GetString("accept-cryo-window-prompt-text-part");
        var note = state.CanPersist
            ? state.Bed ? "strategic-sleep-bed" : "strategic-sleep-pod"
            : state.UnavailableReason;
        _storageWarning.Visible = note != null;
        if (note != null)
            _storageWarning.Text = Loc.GetString(note);
        AcceptButton.Visible = !state.Bed;
        AcceptButton.Text = Loc.GetString(state.CanPersist ? "strategic-sleep-this-round" : "accept-cryo-window-accept-button");
        PersistButton.Visible = state.CanPersist;
    }
}
