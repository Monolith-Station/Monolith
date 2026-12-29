using Content.Client._Mono.Drone;
using Content.Shared._Mono.Drone;
using Robust.Client.UserInterface;

namespace Content.Client._Crescent.DroneControl;

public sealed partial class DroneConsoleBoundUserInterface
{
    private DroneSensorsWindow? _sensorsWindow;

    private void InitializeSensorsPanel(DroneConsoleWindow window)
    {
        window.OnOpenDroneSensors += OpenDroneSensors;
        window.OnSensorsDroneChanged += drone =>
        {
            if (_sensorsWindow is { IsOpen: true } panel && panel.Drone != drone)
                panel.Close();
        };
    }

    private void OpenDroneSensors(NetEntity drone, string name)
    {
        if (_sensorsWindow == null)
        {
            var panel = this.CreateDisposableControl<DroneSensorsWindow>();
            _sensorsWindow = panel;
            panel.OnRefresh += () => SendDroneSensorsMessage(panel, new DroneSensorsRequest(panel.Drone));
            panel.Sensors.OnEmcon += msg => SendDroneSensorsMessage(panel, new DroneSensorsSetEmcon(panel.Drone, msg.Sensor, msg.Enabled, msg.ActiveMode));
            panel.Sensors.OnArc += msg => SendDroneSensorsMessage(panel, new DroneSensorsSetArc(panel.Drone, msg.Sensor, msg.ArcOffsetDegrees));
            panel.Sensors.OnDatalink += msg => SendDroneSensorsMessage(panel, new DroneSensorsSetDatalink(panel.Drone, msg.Codes));
            panel.Sensors.OnDatalinkAll += codes => SendDroneSensorsMessage(panel, new DroneSensorsSetDatalink(panel.Drone, codes, true));
        }

        if (_sensorsWindow.IsOpen && _sensorsWindow.Drone == drone)
        {
            _sensorsWindow.MoveToFront();
            return;
        }

        _sensorsWindow.ShowDrone(drone, name);
    }

    private void SendDroneSensorsMessage(DroneSensorsWindow panel, BoundUserInterfaceMessage message)
    {
        if (panel.IsOpen && _window?.SensorsDrone == panel.Drone)
            SendMessage(message);
    }

    private void ReceiveDroneSensors(DroneSensorsSnapshot snapshot)
    {
        if (_sensorsWindow is { IsOpen: true } panel && panel.Drone == snapshot.Drone)
            panel.UpdateSensors(snapshot.Sensors);
    }
}
