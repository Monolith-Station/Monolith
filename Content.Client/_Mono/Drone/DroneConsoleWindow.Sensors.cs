using System.Linq;

namespace Content.Client._Crescent.DroneControl;

public sealed partial class DroneConsoleWindow
{
    internal event Action<NetEntity, string>? OnOpenDroneSensors;
    internal event Action<NetEntity?>? OnSensorsDroneChanged;
    internal NetEntity? SensorsDrone { get; private set; }

    private void InitializeSensorsButton()
    {
        SensorsBtn.OnPressed += _ =>
        {
            if (SensorsDrone is { } drone && _droneButtons.TryGetValue(drone, out var button))
                OnOpenDroneSensors?.Invoke(drone, button.Text ?? string.Empty);
        };
    }

    private void UpdateSensorsButton()
    {
        NetEntity? drone = SelectedDrones.Count == 1 ? SelectedDrones.First() : null;
        if (drone is { } selected && !_droneButtons.ContainsKey(selected))
            drone = null;

        SensorsBtn.Disabled = drone == null;
        if (SensorsDrone == drone)
            return;

        SensorsDrone = drone;
        OnSensorsDroneChanged?.Invoke(drone);
    }
}
