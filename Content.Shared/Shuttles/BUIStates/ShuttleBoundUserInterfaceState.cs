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
    public SensorsBuiState? Sensors => NavState.Sensors; // Mono
    public GunneryWeaponsState? Gunnery; // Mono

    public ShuttleBoundUserInterfaceState(
        NavInterfaceState navState,
        ShuttleMapInterfaceState mapState, // Mono
        GunneryWeaponsState? gunnery = null) // Mono
    {
        NavState = navState;
        MapState = mapState; // Mono
        Gunnery = gunnery; // Mono
    }
}
