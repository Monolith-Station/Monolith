using Content.Client.Shuttles.UI;
using Content.Client.Message;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Content.Shared._Mono.Sensors;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Events;
using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Robust.Shared.Log;
using Robust.Shared.Map;

// Mono
using Content.Shared._Mono.Shuttles;
using Content.Shared._FarHorizons.StarSystem;

namespace Content.Client.Shuttles.BUI;

[UsedImplicitly]
public sealed partial class ShuttleConsoleBoundUserInterface : BoundUserInterface // Frontier: added partial
{
    [ViewVariables]
    private ShuttleConsoleWindow? _window;
    private DefaultWindow? _liftWarning;

    public ShuttleConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<ShuttleConsoleWindow>();

        _window.RequestFTL += OnFTLRequest;
        _window.RequestBeaconFTL += OnFTLBeaconRequest;
        _window.RequestAutopilot += OnAutopilotRequest; // Mono
        _window.DockRequest += OnDockRequest;
        _window.UndockRequest += OnUndockRequest;
        _window.UndockAllRequest += OnUndockAllRequest;
        _window.ToggleFTLLockRequest += OnToggleFTLLockRequest;

        // Mono
        _window.Sensors.OnEmcon += msg => SendMessage(msg);
        _window.Sensors.OnArc += msg => SendMessage(msg);
        _window.Sensors.OnDatalink += msg => SendMessage(msg);
        _window.Sensors.OnContactLock += net =>
            SendMessage(new SensorsSetLockMessage { Target = net });

        _window.PlanetDescentRequest += OnPlanetDescentRequest;
        NfOpen(); // Frontier
    }

    private void OnToggleFTLLockRequest(List<NetEntity> dockEntities, bool enabled)
    {
        Logger.DebugS("shuttle", $"ShuttleConsoleBUI: Sending FTL lock request with enabled={enabled}, entities={string.Join(", ", dockEntities)}");
        SendMessage(new ToggleFTLLockRequestMessage(dockEntities, enabled));
    }

    private void OnPlanetDescentRequest(NetEntity planet)
    {
        SendPredictedMessage(new PlanetDescentRequestMessage { Planet = planet });
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is not PlanetDescentWarningMessage warning)
            return;

        _liftWarning?.Close();
        var dialog = _liftWarning = new DefaultWindow { Title = Loc.GetString("gravity-generator-descent-title") };
        var content = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };
        dialog.Contents.AddChild(content);
        content.AddChild(new RichTextLabel { SetWidth = 400 }.SetMarkup(Loc.GetString("gravity-generator-descent-warning")));
        content.AddChild(new Label
        {
            Text = Loc.GetString("gravity-generator-descent-question"),
            HorizontalAlignment = Control.HAlignment.Center,
            Margin = new Thickness(0, 20, 0, 0),
        });

        var buttons = new BoxContainer { Align = BoxContainer.AlignMode.Center };
        content.AddChild(buttons);
        var cancel = new Button { Text = Loc.GetString("quick-dialog-ui-cancel") };
        cancel.OnPressed += _ => dialog.Close();
        buttons.AddChild(cancel);
        var confirm = new Button { Text = Loc.GetString("gravity-generator-descent-confirm"), StyleClasses = { "Caution" } };
        confirm.OnPressed += _ =>
        {
            dialog.Close();
            SendPredictedMessage(new PlanetDescentRequestMessage { Planet = warning.Planet, Confirmed = true });
        };
        buttons.AddChild(confirm);

        dialog.OpenCentered();
    }

    private void OnUndockAllRequest(List<NetEntity> dockEntities)
    {
        SendMessage(new UndockAllRequestMessage(dockEntities));
    }

    private void OnUndockRequest(NetEntity entity)
    {
        SendMessage(new UndockRequestMessage()
        {
            DockEntity = entity,
        });
    }

    private void OnDockRequest(NetEntity entity, NetEntity target)
    {
        SendMessage(new DockRequestMessage()
        {
            DockEntity = entity,
            TargetDockEntity = target,
        });
    }

    private void OnFTLBeaconRequest(NetEntity ent, Angle angle)
    {
        SendMessage(new ShuttleConsoleFTLBeaconMessage()
        {
            Beacon = ent,
            Angle = angle,
        });
    }

    private void OnFTLRequest(MapCoordinates obj, Angle angle)
    {
        SendMessage(new ShuttleConsoleFTLPositionMessage()
        {
            Coordinates = obj,
            Angle = angle,
        });
    }

    // Mono
    private void OnAutopilotRequest(MapCoordinates obj, Angle angle)
    {
        SendMessage(new ShuttleConsoleAutopilotPositionMessage()
        {
            Coordinates = obj,
            Angle = angle,
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _liftWarning?.Close();
            _window?.Dispose();
        }
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is not ShuttleBoundUserInterfaceState cState)
            return;

        _window?.UpdateState(Owner, cState);
    }
}
