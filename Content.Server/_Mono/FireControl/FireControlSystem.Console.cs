// Copyright Rane (elijahrane@gmail.com) 2025
// All rights reserved. Relicensed under AGPL with permission

using Content.Server._Mono.Sensors;
using Content.Server._Mono.Ships.Systems;
using Content.Server.Administration.Logs;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Content.Shared.Popups;
using Content.Shared.Shuttles.Components;
using Content.Shared.Power;
using Content.Shared.UserInterface;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;
using System.Numerics;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Sensors.Events;

namespace Content.Server._Mono.FireControl;

public sealed partial class FireControlSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private ShuttleConsoleSystem _shuttleConsoleSystem = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private CrewedShuttleSystem _crewedShuttle = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private ShipSensorsSystem _sensors = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private RadarLockSystem _radarLock = default!;
    [Dependency] private SharedMapSystem _mapMan = default!;

    private bool _completedCheck = false;

    private void InitializeConsole()
    {
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawnComplete);

        SubscribeLocalEvent<FireControlConsoleComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<FireControlConsoleComponent, ComponentShutdown>(OnComponentShutdown);
        SubscribeLocalEvent<FireControlConsoleComponent, AnchorStateChangedEvent>(OnConsoleAnchorChanged);
        SubscribeLocalEvent<FireControlConsoleComponent, FireControlConsoleRefreshServerMessage>(OnRefreshServer);
        SubscribeLocalEvent<FireControlConsoleComponent, FireControlConsoleFireMessage>(OnFire);
        SubscribeLocalEvent<FireControlConsoleComponent, FireControlConsoleShieldRotateMessage>(OnShieldRotate);
        SubscribeLocalEvent<FireControlConsoleComponent, BoundUIOpenedEvent>(OnUIOpened);
        SubscribeLocalEvent<FireControlConsoleComponent, ActivatableUIOpenAttemptEvent>(OnConsoleUIOpenAttempt);

        SubscribeLocalEvent<FireControlConsoleComponent, SensorsSetEmconMessage>(OnSensorsEmcon);
        SubscribeLocalEvent<FireControlConsoleComponent, SensorsSetArcMessage>(OnSensorsArc);
        SubscribeLocalEvent<FireControlConsoleComponent, SensorsSetDatalinkMessage>(OnSensorsDatalink);
        SubscribeLocalEvent<FireControlConsoleComponent, SensorsSetLockMessage>(OnSensorsLock);
        SubscribeLocalEvent<FireControlConsoleComponent, SensorsSetRadarTrackMessage>(OnSensorsTrack);
    }

    // scuffed one-time check of all station control consoles to ensure they're already refreshed
    // given this only happens once, we can assume all refreshed are things like Camelot's gunnery server.
    private void OnSpawnComplete(PlayerSpawnCompleteEvent ev)
    {
        if (_completedCheck)
            return;

        var query = EntityQueryEnumerator<FireControlConsoleComponent>();

        while (query.MoveNext(out var uid, out var console))
        {
            DoRefreshServer(uid, console);
        }

        _completedCheck = true;
    }

    private void OnPowerChanged(EntityUid uid, FireControlConsoleComponent component, PowerChangedEvent args)
    {
        if (args.Powered)
            TryRegisterConsole(uid, component);
        else
            UnregisterConsole(uid, component);
    }

    private void OnConsoleAnchorChanged(EntityUid uid, FireControlConsoleComponent component, ref AnchorStateChangedEvent args)
    {
        if (!component.SharedWithShuttle)
            return;

        if (Transform(uid).Anchored)
            TryRegisterConsole(uid, component);
        else
            UnregisterConsole(uid, component);
    }

    private void OnComponentShutdown(EntityUid uid, FireControlConsoleComponent component, ComponentShutdown args)
    {
        UnregisterConsole(uid, component);
    }

    private void DoRefreshServer(EntityUid uid, FireControlConsoleComponent component)
    {
        // First, clean up any invalid server references across all grids
        CleanupInvalidServerReferences();

        // Get the console's grid to force server reconnection on it
        var consoleGrid = _xform.GetGrid(uid);
        if (consoleGrid != null)
        {
            // Force all servers on this grid to attempt reconnection
            ForceServerReconnectionOnGrid((EntityUid)consoleGrid);
        }

        // Check if the current connected server is still valid
        if (component.ConnectedServer != null)
        {
            if (!Exists(component.ConnectedServer) || !TryComp<FireControlServerComponent>(component.ConnectedServer, out _))
            {
                // Server no longer exists, clear the connection
                component.ConnectedServer = null;
            }
        }

        // Try to register console if not connected or if connection was cleared
        if (component.ConnectedServer == null)
        {
            TryRegisterConsole(uid, component);
        }

        // Refresh controllables if we have a valid server connection
        if (component.ConnectedServer != null &&
            TryComp<FireControlServerComponent>(component.ConnectedServer, out var server) &&
            server.ConnectedGrid != null)
        {
            RefreshControllables((EntityUid)server.ConnectedGrid);
        }

        // Always update UI to reflect current state
        UpdateUi(uid, component);
    }

    private void OnRefreshServer(EntityUid uid, FireControlConsoleComponent component, FireControlConsoleRefreshServerMessage args)
    {
        if (CanUseConsole(uid, component, args))
            DoRefreshServer(uid, component);
    }

    private void OnShieldRotate(EntityUid uid, FireControlConsoleComponent component, FireControlConsoleShieldRotateMessage args)
    {
        if (!CanUseConsole(uid, component, args) || Transform(uid).GridUid is not { } grid ||
            !TryComp<ShipShieldedComponent>(grid, out var shipShield) ||
            shipShield.Source is not { } source ||
            !TryComp<ShipShieldEmitterComponent>(source, out var emitter) ||
            !emitter.CanRotate || // see if its even omni directional in the first place
            emitter.Shielded != grid || emitter.Shield != shipShield.Shield ||
            Transform(source).GridUid != grid)
            return;

        RotateShield(shipShield.Shield, args.Coordinates, emitter); //pass it to other class since we handle physics logic there
    }

    private void OnFire(EntityUid uid, FireControlConsoleComponent component, FireControlConsoleFireMessage args)
    {
        if (!CanUseConsole(uid, component, args)
            || component.ConnectedServer == null
            || !TryComp<FireControlServerComponent>(component.ConnectedServer, out var server)
            || !server.Consoles.Contains(uid))
            return;

        var xform = Transform(uid);
        var grid = xform.GridUid;
        if (grid == null || (component.SharedWithShuttle && server.ConnectedGrid != grid))
            return;

        // Fire the actual weapons
        if (args.Selected.Count > 0)
            FireWeapons((EntityUid)component.ConnectedServer, args.Selected, args.Coordinates, server);
        if (args.Selected.Count > 0 && (component.NextLog == null || component.NextLog < _timing.CurTime))
        {
            var firePos = _transform.ToMapCoordinates(GetCoordinates(args.Coordinates)).Position;
            var ourPos = _transform.GetWorldPosition(grid.Value);
            var grids = new List<Entity<MapGridComponent>>();
            var adjust = new Vector2(component.LogGridLookupRange, component.LogGridLookupRange);
            _mapMan.FindGridsIntersecting(xform.MapID, new Box2(firePos - adjust, firePos + adjust), ref grids, approx: true, includeMap: false);
            grids.RemoveAll(g => g == grid);
            EntityUid? closest = null;
            foreach (var gridUid in grids)
            {
                var newPos = _transform.GetWorldPosition(gridUid);
                if (closest == null || (newPos - firePos).LengthSquared() < (_transform.GetWorldPosition(closest.Value) - firePos).LengthSquared())
                    closest = gridUid;
            }

            _adminLogger.Add(LogType.ShipgunFired, LogImpact.High,
                    $"{ToPrettyString(args.Actor):user} fired weaponry of ship {ToPrettyString(grid):entity} from ({ourPos}) to ({firePos}), closest grid: {ToPrettyString(closest)}");

            component.NextLog = _timing.CurTime + component.LogSpacing;
        }

        if (args.Selected.Count > 0)
            UpdateUi(uid, component);

        // Raise an event to track the cursor position even when not firing
        var fireEvent = new FireControlConsoleFireEvent(args.Coordinates, args.Selected);
        RaiseLocalEvent(uid, fireEvent);
    }

    public void OnUIOpened(EntityUid uid, FireControlConsoleComponent component, BoundUIOpenedEvent args)
    {
        if (component.SharedWithShuttle)
        {
            if (!Equals(args.UiKey, ShuttleConsoleUiKey.Key))
                return;

            if (component.ConnectedServer == null)
                TryRegisterConsole(uid, component);

            _shuttleConsoleSystem.RefreshSharedConsole(uid);
            return;
        }

        UpdateUi(uid, component);
    }

    private bool CanUseConsole(EntityUid uid, FireControlConsoleComponent component, BoundUserInterfaceMessage args)
    {
        if (!component.SharedWithShuttle)
            return Equals(args.UiKey, FireControlConsoleUiKey.Key);

        return Equals(args.UiKey, ShuttleConsoleUiKey.Key)
            && TryComp<PilotComponent>(args.Actor, out var pilot) && pilot.Console == uid
            && SharedGunneryAllowed(uid) && Transform(uid).Anchored && this.IsPowered(uid, EntityManager);
    }

    private bool SharedGunneryAllowed(EntityUid uid) =>
        Transform(uid).GridUid is { } grid && !HasComp<CrewedShuttleComponent>(grid);

    private void OnConsoleUIOpenAttempt(
        EntityUid uid,
        FireControlConsoleComponent component,
        ActivatableUIOpenAttemptEvent args)
    {
        if (component.SharedWithShuttle)
            return;

        var shuttle = _transform.GetParentUid(uid);
        var uiOpen = _crewedShuttle.AnyShuttleConsoleActiveByPlayer(shuttle, args.User);
        var forceOne = HasComp<CrewedShuttleComponent>(shuttle) && !HasComp<AdvancedPilotComponent>(args.User);

        // Crewed shuttles should not allow people to have both gunnery and shuttle consoles open.
        if (uiOpen && forceOne)
        {
            args.Cancel();
            _popup.PopupClient(Loc.GetString("shuttle-console-crewed"), args.User);
        }
    }

    private void OnSensorsEmcon(EntityUid uid, FireControlConsoleComponent component, SensorsSetEmconMessage args)
    {
        if (component.SharedWithShuttle)
            return;

        _sensors.TrySetEmcon(uid, args);
        UpdateUi(uid, component);
    }

    private void OnSensorsArc(EntityUid uid, FireControlConsoleComponent component, SensorsSetArcMessage args)
    {
        if (component.SharedWithShuttle)
            return;

        _sensors.TrySetArc(uid, args);
        UpdateUi(uid, component);
    }

    private void OnSensorsDatalink(EntityUid uid, FireControlConsoleComponent component, SensorsSetDatalinkMessage args)
    {
        if (component.SharedWithShuttle)
            return;

        _sensors.TrySetDatalink(uid, args);
        UpdateUi(uid, component);
    }

    private void UnregisterConsole(EntityUid console, FireControlConsoleComponent? component = null)
    {
        if (!Resolve(console, ref component))
            return;

        if (component.ConnectedServer == null)
            return;

        // Check if server still exists before trying to unregister
        if (Exists(component.ConnectedServer) && TryComp<FireControlServerComponent>(component.ConnectedServer, out var server))
        {
            server.Consoles.Remove(console);
        }

        component.ConnectedServer = null;
        UpdateUi(console, component);
    }

    private bool CanRegister((EntityUid? ServerUid, FireControlServerComponent? ServerComponent) gridServer)
    {
        if (gridServer.ServerComponent == null)
            return false;

        if (gridServer.ServerComponent.EnforceMaxConsoles
            && gridServer.ServerComponent.Consoles.Count >= gridServer.ServerComponent.MaxConsoles)
            return false;

        return true;
    }

    private bool TryRegisterConsole(EntityUid console, FireControlConsoleComponent? consoleComponent = null)
    {
        if (!Resolve(console, ref consoleComponent) ||
            (consoleComponent.SharedWithShuttle && (!SharedGunneryAllowed(console) ||
                !Transform(console).Anchored || !this.IsPowered(console, EntityManager))))
            return false;

        // Clear any existing invalid connection first
        if (consoleComponent.ConnectedServer != null)
        {
            if (!Exists(consoleComponent.ConnectedServer) || !TryComp<FireControlServerComponent>(consoleComponent.ConnectedServer, out _))
            {
                consoleComponent.ConnectedServer = null;
            }
        }

        var gridServer = TryGetGridServer(console);

        if (gridServer.ServerUid == null || gridServer.ServerComponent == null)
            return false;

        var canRegister = CanRegister(gridServer);

        if (canRegister && gridServer.ServerComponent.Consoles.Add(console))
        {
            consoleComponent.ConnectedServer = gridServer.ServerUid;
            UpdateUi(console, consoleComponent);
            return true;
        }

        return false;
    }

    private void OnSensorsLock(EntityUid uid, FireControlConsoleComponent component, SensorsSetLockMessage args)
    {
        if (!CanUseConsole(uid, component, args))
            return;

        if (args.Target is not { } net)
        {
            component.LockedTarget = null;
            if (component.SharedWithShuttle)
                RaiseLocalEvent(uid, new SensorsConsoleRefreshEvent());
            else
                UpdateUi(uid, component);
            return;
        }

        if (!TryGetEntity(net, out var target) || !_radarLock.CanLock(uid, target.Value))
        {
            var hasFcr = Transform(uid).GridUid is { } gridUid && _radarLock.HasLockCapableRadar(gridUid);
            _popup.PopupEntity(Loc.GetString(hasFcr ? "gunnery-emcon-lock-failed" : "gunnery-emcon-no-fcr"), uid, args.Actor);
            return;
        }

        var previous = component.LockedTarget;
        component.LockedTarget = target;

        if (previous != target)
        {
            var grid = Transform(target.Value).GridUid ?? target.Value;
            RaiseLocalEvent(new RadarLockAcquiredEvent(uid, grid));
        }

        RaiseLocalEvent(uid, new SensorsConsoleRefreshEvent());
    }

    private void OnSensorsTrack(EntityUid uid, FireControlConsoleComponent component, SensorsSetRadarTrackMessage args)
    {
        if (!CanUseConsole(uid, component, args))
            return;

        component.RadarTrackEnabled = args.Enabled;
        RaiseLocalEvent(uid, new SensorsConsoleRefreshEvent());
    }

    private void UpdateUi(EntityUid uid, FireControlConsoleComponent? component = null)
    {
        if (!Resolve(uid, ref component))
            return;

        if (component.SharedWithShuttle)
        {
            if (_ui.IsUiOpen(uid, ShuttleConsoleUiKey.Key))
                _shuttleConsoleSystem.UpdateSharedGunnery(uid, BuildSharedGunnery(uid, component));
            return;
        }

        var navState = _shuttleConsoleSystem.GetNavState(uid, _shuttleConsoleSystem.GetAllDocks());
        var sensorsState = _sensors.BuildBuiState(uid);
        navState.Sensors = sensorsState;
        navState.Lock = _radarLock.BuildLockState(uid, component);

        var weapons = BuildWeapons(uid, component);
        _ui.SetUiState(uid, FireControlConsoleUiKey.Key,
            new FireControlConsoleBoundInterfaceState(weapons.Connected, weapons.Weapons, navState, sensorsState));
    }

    internal GunneryWeaponsState? BuildSharedGunnery(EntityUid uid, FireControlConsoleComponent component)
    {
        if (!component.SharedWithShuttle || !SharedGunneryAllowed(uid))
            return null;

        return BuildWeapons(uid, component);
    }

    private GunneryWeaponsState BuildWeapons(EntityUid uid, FireControlConsoleComponent component)
    {
        if (!TryComp<FireControlServerComponent>(component.ConnectedServer, out var server) ||
            !server.Consoles.Contains(uid) ||
            (component.SharedWithShuttle && server.ConnectedGrid != Transform(uid).GridUid))
            return new GunneryWeaponsState(false, []);

        var controllables = new FireControllableEntry[server.Controlled.Count];
        var index = 0;
        foreach (var controllable in server.Controlled)
        {
            var (ammoCount, hasManualReload) = GetWeaponAmmunitionInfo(controllable);
            TryComp<FireControllableComponent>(controllable, out var fcComp);
            controllables[index++] = new FireControllableEntry(GetNetEntity(controllable),
                GetNetCoordinates(Transform(controllable).Coordinates), MetaData(controllable).EntityName,
                ammoCount, hasManualReload, fcComp?.IgnoreLos ?? false);
        }

        return new GunneryWeaponsState(true, controllables);
    }

    /// <summary>
    /// Gets ammo information for a weapon to determine if it has manual reload.
    /// </summary>
    private (int? ammoCount, bool hasManualReload) GetWeaponAmmunitionInfo(EntityUid weaponEntity)
    {
        if (TryComp<BasicEntityAmmoProviderComponent>(weaponEntity, out var basicAmmo))
        {
            var hasRecharge = HasComp<RechargeBasicEntityAmmoComponent>(weaponEntity);

            return (basicAmmo.Count, !hasRecharge);
        }

        if (TryComp<BallisticAmmoProviderComponent>(weaponEntity, out var ballisticAmmo))
        {
            // if we're InfiniteUnspawned consider us to be non-reloading when at 0 ammo
            return (ballisticAmmo.Count, ballisticAmmo.Cycleable && (ballisticAmmo.Count != 0 || !ballisticAmmo.InfiniteUnspawned));
        }

        if (TryComp<MagazineAmmoProviderComponent>(weaponEntity, out _))
        {
            var magazineEntity = GetMagazineEntity(weaponEntity);
            if (magazineEntity != null)
            {
                if (TryComp<BallisticAmmoProviderComponent>(magazineEntity, out var magazineBallisticAmmo))
                {
                    var hasAmmo = magazineBallisticAmmo.Cycleable
                             && (magazineBallisticAmmo.Count != 0 || !magazineBallisticAmmo.InfiniteUnspawned);
                    return (magazineBallisticAmmo.Count, hasAmmo);
                }

                if (TryComp<BasicEntityAmmoProviderComponent>(magazineEntity, out var magazineBasicAmmo))
                {
                    var hasRecharge = HasComp<RechargeBasicEntityAmmoComponent>(magazineEntity);
                    return (magazineBasicAmmo.Count, !hasRecharge);
                }
            }
        }

        if (TryComp<ProjectileBatteryAmmoProviderComponent>(weaponEntity, out _)
            || TryComp<HitscanBatteryAmmoProviderComponent>(weaponEntity, out _)
            )
        {
            var amm = new GetAmmoCountEvent();
            RaiseLocalEvent(weaponEntity, ref amm, false);
            return (amm.Count, true);
        }

        return (null, false);
    }

    /// <summary>
    /// Gets the magazine entity from a weapon's magazine slot.
    /// </summary>
    private EntityUid? GetMagazineEntity(EntityUid weaponEntity)
    {
        if (!_containers.TryGetContainer(weaponEntity, "gun_magazine", out var container) ||
            container is not ContainerSlot slot)
        {
            return null;
        }

        return slot.ContainedEntity;
    }
}
