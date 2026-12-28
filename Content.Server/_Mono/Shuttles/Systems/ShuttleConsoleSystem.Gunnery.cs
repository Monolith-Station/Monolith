using System.Linq;
using Content.Server._Mono.FireControl;
using Content.Shared._Mono.FireControl;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleConsoleSystem
{
    [Dependency] private FireControlSystem _fireControl = default!;

    internal void RefreshSharedConsole(EntityUid uid)
    {
        DockingInterfaceState? docks = null;
        UpdateState(uid, ref docks);
    }

    internal void UpdateSharedGunnery(EntityUid uid, GunneryWeaponsState? gunnery)
    {
        if (!_ui.TryGetUiState<ShuttleBoundUserInterfaceState>(uid, ShuttleConsoleUiKey.Key, out var state))
            return;

        if (ReferenceEquals(state.Gunnery, gunnery) ||
            (state.Gunnery is { } previous && gunnery is { } current &&
                previous.Connected == current.Connected && previous.Weapons.SequenceEqual(current.Weapons)))
            return;

        _ui.SetUiState(uid, ShuttleConsoleUiKey.Key,
            new ShuttleBoundUserInterfaceState(state.NavState, state.MapState, state.DockState, state.Sensors, gunnery));
    }
}
