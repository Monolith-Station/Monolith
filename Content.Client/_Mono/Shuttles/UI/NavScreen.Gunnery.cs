using Content.Client._Mono.FireControl.UI;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Content.Shared.Shuttles.BUIStates;
using Robust.Client.UserInterface;

namespace Content.Client.Shuttles.UI;

public sealed partial class NavScreen
{
    private ShuttleNavControl NavRadar = default!;
    internal GunneryWeaponsPanel? GunneryWeapons { get; private set; }
    internal event Action<BoundUserInterfaceMessage>? GunneryMessage;

    private void SetNavRadar(ShuttleNavControl radar)
    {
        NavRadarHost.RemoveAllChildren();
        NavRadar = radar;
        radar.VerticalExpand = true;
        radar.HorizontalExpand = true;
        NavRadarHost.AddChild(radar);
    }

    internal void UpdateGunnery(EntityUid owner, ShuttleBoundUserInterfaceState state)
    {
        if (state.Gunnery == null && GunneryWeapons == null)
            return;

        if (GunneryWeapons == null)
            InitializeGunnery(owner);

        var panel = GunneryWeapons!;
        var radar = (FireControlNavControl) NavRadar;
        var enabled = state.Gunnery != null;
        if (panel.Visible != enabled)
        {
            panel.Visible = enabled;
            radar.SetCompact(enabled);
            radar.UpdateSelectedWeapons(enabled ? panel.SelectedWeapons : null);
            radar.LockMode = enabled && panel.LockMode;
            radar.DefaultCursorShape = enabled ? CursorShape.Crosshair : CursorShape.Arrow;
        }

        radar.UpdateControllables(state.Gunnery?.Weapons);
        panel.UpdateStatus(state.Gunnery?.Connected ?? false, state.Gunnery?.Weapons ?? [],
            state.NavState.Lock?.RadarTrackEnabled ?? false);
    }

    private void InitializeGunnery(EntityUid owner)
    {
        var panel = new GunneryWeaponsPanel { Visible = false };
        GunneryWeapons = panel;
        AddChild(panel);
        panel.SetPositionInParent(0);
        panel.SetupWeaponGroups(_entManager.GetNetEntity(owner));

        var radar = new FireControlNavControl(256f)
        {
            ShowIFF = NavRadar.ShowIFF,
            ShowIFFDetailed = NavRadar.ShowIFFDetailed,
            ShowDocks = NavRadar.ShowDocks,
            ShowMarkers = NavRadar.ShowMarkers,
            IFFFilter = NavRadar.IFFFilter,
            MaximumIFFDistance = NavRadar.MaximumIFFDistance,
        };
        SetNavRadar(radar);

        void Send(BoundUserInterfaceMessage message)
        {
            if (panel.VisibleInTree)
                GunneryMessage?.Invoke(message);
        }

        panel.OnServerRefresh += () => Send(new FireControlConsoleRefreshServerMessage());
        panel.OnRadarTrack += enabled => Send(new SensorsSetRadarTrackMessage { Enabled = enabled });
        panel.OnLockModeChanged += enabled => radar.LockMode = enabled;
        radar.OnLockTarget += net => Send(new SensorsSetLockMessage { Target = net });
        radar.OnClearLock += () => Send(new SensorsSetLockMessage());
        radar.OnRadarClick += coords =>
        {
            if (!panel.VisibleInTree || !panel.Connected || !coords.IsValid(_entManager))
                return;

            if (!radar.IsMouseDown())
                Send(new FireControlConsoleFireMessage([], _entManager.GetNetCoordinates(coords)));
            else if (panel.SelectedWeapons.Count > 0)
                Send(new FireControlConsoleFireMessage(new List<NetEntity>(panel.SelectedWeapons),
                    _entManager.GetNetCoordinates(coords)));
        };
        radar.OnRadarShieldRotate += coords =>
        {
            if (radar.IsShieldRotateKeyDown() && coords.IsValid(_entManager))
                Send(new FireControlConsoleShieldRotateMessage(_entManager.GetNetCoordinates(coords)));
        };
    }

    protected override void VisibilityChanged(bool newVisible)
    {
        base.VisibilityChanged(newVisible);
        if (!newVisible)
            GunneryWeapons?.CancelGroupEdit();
    }
}
