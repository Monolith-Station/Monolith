// Copyright Rane (elijahrane@gmail.com) 2025
// All rights reserved. Relicensed under AGPL with permission

using Content.Shared._Mono.Drill;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Robust.Shared.Map;

namespace Content.Client._Mono.FireControl.UI;

[UsedImplicitly]
public sealed class FireControlConsoleBoundUserInterface : BoundUserInterface
{
    [ViewVariables]
    private FireControlWindow? _window;

    public FireControlConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<FireControlWindow>();
        _window.Weapons.SetupWeaponGroups(EntMan.GetNetEntity(Owner));
        _window.EnableSurvey(msg => SendMessage(msg));

        _window.Sensors.OnEmcon += msg => SendMessage(msg);
        _window.Sensors.OnArc += msg => SendMessage(msg);
        _window.Sensors.OnDatalink += msg => SendMessage(msg);
        _window.Sensors.OnContactLock += net =>
            SendMessage(new SensorsSetLockMessage { Target = net });

        _window.OnLock += msg => SendMessage(msg);
        _window.Weapons.OnRadarTrack += enabled => SendMessage(new SensorsSetRadarTrackMessage { Enabled = enabled });
        _window.Radar.OnLockTarget += net =>
            SendMessage(new SensorsSetLockMessage { Target = net });
        _window.Radar.OnClearLock += () =>
            SendMessage(new SensorsSetLockMessage { Target = null });

        _window.Weapons.OnServerRefresh += OnRefreshServer;

        _window.Radar.OnRadarClick += coords =>
        {
            var netCoords = EntMan.GetNetCoordinates(coords);

            // Send empty list of weapons for cursor tracking only when not clicking
            // This allows guided missiles to follow the cursor without firing weapons
            if (!_window.Radar.IsMouseDown())
                SendCursorUpdateMessage(netCoords);
            else
                // Normal fire message when actually clicking
                SendFireMessage(netCoords);
        };

        _window.Radar.OnRadarShieldRotate += (coords) =>
        {
            var netCoords = EntMan.GetNetCoordinates(coords);
            if(_window != null && _window.Radar.IsShieldRotateKeyDown()){
                SendMessage(new FireControlConsoleShieldRotateMessage(netCoords));
            }
        };

        _window.Radar.DefaultCursorShape = Control.CursorShape.Crosshair;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is SurveyUpdate survey)
            _window?.ShowSurvey(survey);
    }

    private void OnRefreshServer()
    {
        SendMessage(new FireControlConsoleRefreshServerMessage());
    }

    private void SendFireMessage(NetCoordinates coordinates)
    {
        if (_window?.SelectedWeapons is { Count: > 0 } selected)
            SendMessage(new FireControlConsoleFireMessage(new List<NetEntity>(selected), coordinates));
    }

    private void SendCursorUpdateMessage(NetCoordinates coordinates)
    {
        // Send an empty weapon list to indicate this is just a cursor update, not a firing action
        SendMessage(new FireControlConsoleFireMessage(new List<NetEntity>(), coordinates));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (state is not FireControlConsoleBoundInterfaceState castState)
            return;

        _window?.UpdateStatus(castState);

        if (_window?.Radar is FireControlNavControl navControl)
        {
            navControl.SetConsole(Owner);
            navControl.UpdateControllables(castState.FireControllables);
            navControl.SetRadarLockState(castState.NavState.Lock);
        }
    }
}
