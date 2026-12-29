using Content.Shared._Mono.FireControl; // Mono
using Content.Shared._Mono.Sensors;
using Content.Shared.Shuttles.UI.MapObjects;
using Robust.Shared.Serialization;

namespace Content.Shared.Shuttles.BUIStates;

[Serializable, NetSerializable]
public sealed class ShuttleBoundUserInterfaceState : BoundUserInterfaceState
{
    public NavInterfaceState NavState;
    public ShuttleMapInterfaceState MapState;
    public DockingInterfaceState DockState;
    public SensorsBuiState? Sensors;
    public GunneryWeaponsState? Gunnery; // Mono

    public ShuttleBoundUserInterfaceState(
        NavInterfaceState navState,
        ShuttleMapInterfaceState mapState,
        DockingInterfaceState dockState,
        SensorsBuiState? sensors = null,
        GunneryWeaponsState? gunnery = null) // Mono
    {
        NavState = navState;
        MapState = mapState;
        DockState = dockState;
        Sensors = sensors;
        Gunnery = gunnery; // Mono
    }
}
