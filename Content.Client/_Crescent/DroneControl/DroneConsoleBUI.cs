using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Drone; // Mono
using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Robust.Shared.Map;

namespace Content.Client._Crescent.DroneControl;

[UsedImplicitly]
public sealed partial class DroneConsoleBoundUserInterface : BoundUserInterface
{
    [Dependency] private IEntityManager _entMan = default!;

    private DroneConsoleWindow? _window;

    public DroneConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<DroneConsoleWindow>();

        // Mono Start
        _window.OnWaypointOrder += OnWaypointOrder;
        _window.OnReturnOrder += selected => SendMessage(new DroneConsoleReturnMessage(new(selected)));
        _window.OnClearOrders += selected => SendMessage(new DroneClearWaypointsMessage(new(selected)));
        InitializeSensorsPanel(_window);
        // Mono End
        _window.SetConsole(Owner);
    }

    // Mono Start
    private void OnWaypointOrder(DroneOrderType order, EntityCoordinates coords, bool append)
    {
        if (_window is not { SelectedDrones.Count: > 0 } window)
            return;

        SendMessage(new DroneWaypointMessage(new(window.SelectedDrones), order, _entMan.GetNetCoordinates(coords), append));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is DroneWaypointStateMessage route)
            _window?.SetWaypoints(route);
        else if (message is DroneSensorsSnapshot sensors)
            ReceiveDroneSensors(sensors);
    }
    // Mono End

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is DroneConsoleBoundUserInterfaceState cast)
        {
            _window?.UpdateState(cast);
        }
    }
}
