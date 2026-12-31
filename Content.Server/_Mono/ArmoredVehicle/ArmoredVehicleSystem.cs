using System.Linq;
using System.Numerics;
using Content.Server._Mono.Grid;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Actions;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.DoAfter;
using Content.Shared.Gravity;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Movement.Systems;
using Content.Shared.Parallax;
using Content.Shared.Physics;
using Content.Shared.Pinpointer;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedContentEyeSystem _zoom = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedEyeSystem _eye = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        InitializeDamage();
        InitializePlant();
        InitializeWreck();
        SubscribeLocalEvent<ArmoredVehicleComponent, MoveInputEvent>(OnThrottle);
        SubscribeLocalEvent<ArmoredVehicleComponent, InteractHandEvent>(OnBoard);
        SubscribeLocalEvent<ArmoredVehicleComponent, EnterDriverHatchEvent>(OnClimb);
        SubscribeLocalEvent<ArmoredVehicleComponent, EntityTerminatingEvent>(OnRemoved);
        SubscribeLocalEvent<VehicleExitComponent, InteractHandEvent>(OnExit);
        SubscribeLocalEvent<VehicleExitComponent, GetVerbsEvent<AlternativeVerb>>(OnLockVerbs);
        SubscribeLocalEvent<ArmoredDriverSeatComponent, StrappedEvent>(OnStrapped);
        SubscribeLocalEvent<ArmoredDriverSeatComponent, UnstrappedEvent>(OnUnstrapped);
        SubscribeLocalEvent<VehiclePeriscopeComponent, InteractHandEvent>(OnPeriscope);
        SubscribeLocalEvent<VehicleViewerComponent, ToggleVehicleCabinViewEvent>(OnCabinView);
        SubscribeLocalEvent<VehicleViewerComponent, ToggleVehicleDisplayEvent>(OnDisplay);
        SubscribeLocalEvent<VehicleViewerComponent, MoveInputEvent>(OnMove);
        SubscribeLocalEvent<VehicleViewerComponent, MapUidChangedEvent>(OnLeave);
        SubscribeLocalEvent<VehicleViewerComponent, PlayerDetachedEvent>(OnDetached);
        SubscribeLocalEvent<VehicleViewerComponent, MobStateChangedEvent>(OnState);
        SubscribeLocalEvent<VehicleViewerComponent, ComponentShutdown>(OnStopViewing);
    }

    private EntityUid EnsureCabin(Entity<ArmoredVehicleComponent> hull)
    {
        if (hull.Comp.Interior is { } existing && !TerminatingOrDeleted(existing))
            return existing;

        var map = _maps.CreateMap(out var id);
        hull.Comp.Interior = map;
        AddComp<VehicleCabinComponent>(map).Hull = hull;
        EnsureComp<ParallaxComponent>(map).Parallax = "Blank";
        var gravity = EnsureComp<GravityComponent>(map);
        gravity.Enabled = gravity.Inherent = true;
        _maps.SetAmbientLight(id, hull.Comp.CabinLight);
        _atmos.SetMapAtmosphere(map, false, hull.Comp.Air);
        var grid = EnsureComp<MapGridComponent>(map);
        EnsureComp<GridAtmosphereComponent>(map);
        EnsureComp<GridExplosionResistanceComponent>(map).TileBreakScale = 0;
        var floor = new Tile(_tiles[hull.Comp.Floor].TileId);
        var tiles = new List<(Vector2i, Tile)>(8);
        for (var x = 0; x < 4; x++)
        for (var y = 0; y < 2; y++)
            tiles.Add((new Vector2i(x, y), floor));
        _maps.SetTiles((map, grid), tiles);

        foreach (var (index, _) in tiles)
        {
            var lining = index.X is 0 or 3 ? hull.Comp.Corner : hull.Comp.Lining;
            var facing = (index.X, index.Y) switch
            {
                (3, 0) => Direction.East,
                (0, 1) => Direction.West,
                (_, 1) => Direction.North,
                _ => Direction.South,
            };
            SpawnAttachedTo(lining, new EntityCoordinates(map, index.X + 0.5f, index.Y + 0.5f), rotation: facing.ToAngle());
        }
        hull.Comp.AirInitialized = false;
        hull.Comp.Shell = SpawnAttachedTo(hull.Comp.Cabin, new EntityCoordinates(map, 1.5f, 0.5f));
        SpawnAttachedTo(hull.Comp.Ramp, new EntityCoordinates(map, 0.5f, 0.5f));
        SpawnAttachedTo(hull.Comp.Hatch, new EntityCoordinates(map, 2.5f, 0.5f));
        SpawnAttachedTo(hull.Comp.Periscope, new EntityCoordinates(map, 2.5f, 1.5f));
        SpawnAttachedTo(hull.Comp.ExtinguisherRack, new EntityCoordinates(map, 2.5f, 1.5f));
        foreach (var seat in hull.Comp.PassengerSeats)
        for (var x = 0.5f; x < 2; x++)
        {
            SpawnAttachedTo(seat, new EntityCoordinates(map, x, 1.5f));
            SpawnAttachedTo(seat, new EntityCoordinates(map, x, 0.5f), rotation: Direction.North.ToAngle());
        }
        hull.Comp.Plant = SpawnAttachedTo(hull.Comp.Engine, new EntityCoordinates(map, 3.5f, 0.5f));
        hull.Comp.DriverSeat = SpawnAttachedTo(hull.Comp.Seat, new EntityCoordinates(map, 3.5f, 1.5f), rotation: Direction.East.ToAngle());
        return map;
    }

    private bool TryHull(EntityUid inside, out Entity<ArmoredVehicleComponent> hull)
    {
        hull = default;
        if (!TryComp<VehicleCabinComponent>(Transform(inside).MapUid, out var cabin) ||
            !TryComp<ArmoredVehicleComponent>(cabin.Hull, out var vehicle) || TerminatingOrDeleted(cabin.Hull))
            return false;

        hull = (cabin.Hull, vehicle);
        return true;
    }

    private void OnBoard(Entity<ArmoredVehicleComponent> hull, ref InteractHandEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        var user = args.User;
        var local = _transform.ToCoordinates(hull.Owner, _transform.GetMapCoordinates(user)).Position;
        var hatch = local.X > 0 && local.Y < 0;
        if (!CanBoard(hull, user, hatch))
            return;

        if (!hatch)
        {
            var destination = new EntityCoordinates(EnsureCabin(hull), 0.5f, 1f);
            Transfer(user, _transform.ToMapCoordinates(destination), true);
            _mover.ResetCamera(user);
            PlayBoth(hull, hull.Comp.RampSound);
            return;
        }

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, hull.Comp.ClimbTime, new EnterDriverHatchEvent(), hull, hull)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        });
    }

    private bool CanBoard(Entity<ArmoredVehicleComponent> hull, EntityUid user, bool hatch)
    {
        if (_buckle.IsBuckled(user) || _containers.IsEntityInContainer(user) ||
            Transform(hull).MapUid != Transform(user).MapUid || HasComp<RelayInputMoverComponent>(user))
            return false;

        var offset = hatch ? hull.Comp.HatchOffset : hull.Comp.RampOffset;
        if (!_interaction.InRangeUnobstructed(user, new EntityCoordinates(hull, offset), predicate: e => e == hull.Owner))
        {
            _popup.PopupEntity(Loc.GetString("armored-vehicle-entry"), hull, user);
            return false;
        }

        if (hatch ? hull.Comp.HatchLocked : hull.Comp.RampLocked)
        {
            _audio.PlayGlobal(hull.Comp.DeniedSound, user);
            _popup.PopupEntity(Loc.GetString(hatch ? "armored-vehicle-hatch-locked" : "armored-vehicle-ramp-locked"), hull, user);
            return false;
        }

        if (hatch && (!HasComp<BuckleComponent>(user) ||
            TryComp<StrapComponent>(hull.Comp.DriverSeat, out var seat) && seat.BuckledEntities.Count > 0))
        {
            _popup.PopupEntity(Loc.GetString("armored-vehicle-seat-taken"), hull, user);
            return false;
        }

        return Fits(hull, user, hatch);
    }

    private void OnClimb(Entity<ArmoredVehicleComponent> hull, ref EnterDriverHatchEvent args)
    {
        if (args.Cancelled || args.Handled || !CanBoard(hull, args.User, true))
            return;

        args.Handled = true;
        EnsureCabin(hull);
        var origin = Transform(args.User).Coordinates;
        Transfer(args.User, _transform.GetMapCoordinates(hull.Comp.DriverSeat), false);
        if (!_buckle.TryBuckle(args.User, args.User, hull.Comp.DriverSeat))
            _transform.SetCoordinates(args.User, origin);
        else
        {
            _mover.ResetCamera(args.User);
            PlayBoth(hull, hull.Comp.HatchSound);
        }
    }

    private void OnLockVerbs(Entity<VehicleExitComponent> exit, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !args.CanComplexInteract || !TryHull(exit, out var hull))
            return;

        var user = args.User;
        var hatch = exit.Comp.Hatch;
        var locked = hatch ? hull.Comp.HatchLocked : hull.Comp.RampLocked;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(locked ? "armored-vehicle-unlock" : "armored-vehicle-lock"),
            Act = () =>
            {
                ToggleLock(hull, hatch);
                UpdateDisplay(hull);
                var message = hatch
                    ? locked ? "armored-vehicle-hatch-unlocked" : "armored-vehicle-hatch-locked"
                    : locked ? "armored-vehicle-ramp-unlocked" : "armored-vehicle-ramp-locked";
                _popup.PopupEntity(Loc.GetString(message), exit, user);
            },
        });
    }

    private void ToggleLock(Entity<ArmoredVehicleComponent> hull, bool hatch)
    {
        ref var locked = ref (hatch ? ref hull.Comp.HatchLocked : ref hull.Comp.RampLocked);
        locked = !locked;
        PlayBoth(hull, locked ? hull.Comp.LockSound : hull.Comp.UnlockSound);
    }

    private void OnExit(Entity<VehicleExitComponent> exit, ref InteractHandEvent args)
    {
        if (args.Handled || !TryHull(exit, out var hull))
            return;

        args.Handled = true;
        var user = args.User;
        if (_buckle.IsBuckled(user))
        {
            _popup.PopupEntity(Loc.GetString("armored-vehicle-buckled"), exit, user);
            return;
        }

        var hatch = exit.Comp.Hatch;
        if (hatch ? hull.Comp.HatchLocked : hull.Comp.RampLocked)
        {
            _audio.PlayGlobal(hull.Comp.DeniedSound, user);
            _popup.PopupEntity(Loc.GetString(hatch ? "armored-vehicle-hatch-locked" : "armored-vehicle-ramp-locked"), exit, user);
            return;
        }

        var offset = hatch ? hull.Comp.HatchOffset : hull.Comp.RampOffset;
        var destination = _transform.ToMapCoordinates(new EntityCoordinates(hull, offset));
        if (!IsExitClear(hull, destination))
        {
            _popup.PopupEntity(Loc.GetString("armored-vehicle-blocked"), exit, user);
            return;
        }

        Transfer(user, destination, !hatch);
        PlayBoth(hull, hatch ? hull.Comp.HatchSound : hull.Comp.RampSound);
    }

    private bool IsExitClear(EntityUid vehicle, MapCoordinates destination)
    {
        var box = Box2.CenteredAround(destination.Position, new Vector2(0.7f));
        var filter = new QueryFilter { MaskBits = (int) CollisionGroup.MobMask };
        return _lookup.ForEachFixtureIntersecting(destination.MapId, box, ref vehicle, new ExitClear(), new FixtureQueryArgs(filter));
    }

    private struct ExitClear : IFixtureQueryCallback<EntityUid>
    {
        public bool Invoke(ref EntityUid vehicle, in FixtureProxy fixture) => fixture.Entity == vehicle;
    }

    private void OnStrapped(Entity<ArmoredDriverSeatComponent> seat, ref StrappedEvent args)
    {
        var user = args.Buckle.Owner;
        if (!TryHull(seat, out var hull) || !StartViewing(hull, user, true))
        {
            _buckle.Unbuckle(user, null);
            return;
        }

        _mover.SetRelay(user, hull);
        hull.Comp.Driver = user;
        SetEngine(hull, true);
        _ui.OpenUi(seat.Owner, VehicleUiKey.Display, user);
        UpdateDisplay(hull);
    }

    private void OnUnstrapped(Entity<ArmoredDriverSeatComponent> seat, ref UnstrappedEvent args)
    {
        var user = args.Buckle.Owner;
        if (TryHull(seat, out var hull))
        {
            SetNightVision(hull, false);
            hull.Comp.Driver = null;
            _ui.CloseUi(hull.Owner, StationMapUiKey.Key, user);
        }
        _ui.CloseUi(seat.Owner, VehicleUiKey.Display, user);
        RemComp<VehicleViewerComponent>(user);
    }

    private void OnPeriscope(Entity<VehiclePeriscopeComponent> scope, ref InteractHandEvent args)
    {
        if (!args.Handled && !_buckle.IsBuckled(args.User) && TryHull(scope, out var hull) && StartViewing(hull, args.User, false))
        {
            args.Handled = true;
            _audio.PlayGlobal(hull.Comp.OpticsSound, args.User);
        }
    }

    private bool StartViewing(Entity<ArmoredVehicleComponent> hull, EntityUid user, bool driving)
    {
        if (!HasComp<ActorComponent>(user) || HasComp<RelayInputMoverComponent>(user) ||
            !TryComp<EyeComponent>(user, out var eye) || eye.Target != null ||
            !TryComp<ContentEyeComponent>(user, out var zoom) || HasComp<VehicleViewerComponent>(user))
            return false;

        var viewer = AddComp<VehicleViewerComponent>(user);
        viewer.Hull = hull;
        viewer.Driving = driving;
        if (driving)
        {
            _actions.AddAction(user, ref viewer.ViewAction, hull.Comp.CabinViewAction);
            _actions.AddAction(user, ref viewer.DisplayAction, hull.Comp.DisplayAction);
        }
        viewer.MaxZoom = zoom.MaxZoom;
        viewer.Zoom = zoom.TargetZoom;
        _eye.SetTarget(user, hull, eye);
        if (driving)
            SetDriverZoom(user, zoom, hull.Comp.DriverZoom);
        else
            _zoom.SetMaxZoom(user, new Vector2(hull.Comp.PeriscopeZoom), zoom);
        return true;
    }

    private void SetDriverZoom(EntityUid user, ContentEyeComponent zoom, float scale)
    {
        var target = new Vector2(scale);
        _zoom.SetMaxZoom(user, target, zoom);
        _zoom.SetZoom(user, target, eye: zoom);
    }

    private void RestoreZoom(Entity<VehicleViewerComponent> viewer, ContentEyeComponent zoom)
    {
        _zoom.SetMaxZoom(viewer, viewer.Comp.MaxZoom, zoom);
        _zoom.SetZoom(viewer, viewer.Comp.Zoom, eye: zoom);
    }

    private void OnDisplay(Entity<VehicleViewerComponent> viewer, ref ToggleVehicleDisplayEvent args)
    {
        if (args.Handled || !viewer.Comp.Driving || !TryHull(viewer, out var hull) || hull.Comp.Driver != viewer.Owner)
            return;

        args.Handled = _ui.TryToggleUi(hull.Comp.DriverSeat, VehicleUiKey.Display, viewer.Owner);
        viewer.Comp.ReopenDisplay = false;
        UpdateDisplay(hull);
    }

    private void OnCabinView(Entity<VehicleViewerComponent> viewer, ref ToggleVehicleCabinViewEvent args)
    {
        if (args.Handled || !viewer.Comp.Driving || !TryHull(viewer, out var hull) || hull.Comp.Driver != viewer.Owner ||
            !TryComp<EyeComponent>(viewer, out var eye) || eye.Target != null && eye.Target != hull.Owner ||
            !TryComp<ContentEyeComponent>(viewer, out var zoom))
            return;

        args.Handled = true;
        var seat = hull.Comp.DriverSeat;
        var inside = eye.Target == hull.Owner;
        _eye.SetTarget(viewer, inside ? null : hull.Owner, eye);
        _actions.SetToggled(viewer.Comp.ViewAction, inside);
        if (hull.Comp.NightVision)
            _nightVision.SetEnabled(seat, !inside, viewer.Owner);
        _audio.PlayGlobal(hull.Comp.OpticsSound, viewer.Owner);
        if (inside)
        {
            RestoreZoom(viewer, zoom);
            _mover.ResetCamera(viewer);
            viewer.Comp.ReopenDisplay = _ui.IsUiOpen(seat, VehicleUiKey.Display, viewer.Owner);
            _ui.CloseUi(seat, VehicleUiKey.Display, viewer.Owner);
            _ui.CloseUi(hull.Owner, StationMapUiKey.Key, viewer.Owner);
        }
        else
        {
            SetDriverZoom(viewer, zoom, hull.Comp.DriverZoom);
            if (!viewer.Comp.ReopenDisplay)
                return;

            _ui.OpenUi(seat, VehicleUiKey.Display, viewer.Owner);
            UpdateDisplay(hull);
        }
    }

    private void OnMove(Entity<VehicleViewerComponent> viewer, ref MoveInputEvent args)
    {
        if (!viewer.Comp.Driving && args.HasDirectionalMovement)
            RemComp<VehicleViewerComponent>(viewer);
    }

    private void OnDetached(Entity<VehicleViewerComponent> viewer, ref PlayerDetachedEvent args)
    {
        StopViewing(viewer);
    }

    private void OnLeave(Entity<VehicleViewerComponent> viewer, ref MapUidChangedEvent args)
    {
        StopViewing(viewer);
    }

    private void OnState(Entity<VehicleViewerComponent> viewer, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Alive)
            StopViewing(viewer);
    }

    private void StopViewing(Entity<VehicleViewerComponent> viewer)
    {
        if (viewer.Comp.Driving)
            _buckle.Unbuckle(viewer.Owner, null);
        RemComp<VehicleViewerComponent>(viewer);
    }

    private void OnStopViewing(Entity<VehicleViewerComponent> viewer, ref ComponentShutdown args)
    {
        if (viewer.Comp.ViewAction != null)
            _actions.RemoveAction(viewer.Comp.ViewAction);
        if (viewer.Comp.DisplayAction != null)
            _actions.RemoveAction(viewer.Comp.DisplayAction);
        if (viewer.Comp.Driving && TryComp<RelayInputMoverComponent>(viewer, out var relay) && relay.RelayEntity == viewer.Comp.Hull)
            RemComp<RelayInputMoverComponent>(viewer);
        if (TryComp<EyeComponent>(viewer, out var eye) && eye.Target == viewer.Comp.Hull)
            _eye.SetTarget(viewer, null, eye);
        if (TryComp<ContentEyeComponent>(viewer, out var zoom))
            RestoreZoom(viewer, zoom);
    }

    private void OnRemoved(Entity<ArmoredVehicleComponent> hull, ref EntityTerminatingEvent args)
    {
        if (hull.Comp.Interior is not { } map || TerminatingOrDeleted(map))
            return;

        if (TerminatingOrDeleted(Transform(hull).MapUid))
        {
            QueueDel(map);
            return;
        }

        foreach (var occupant in Contents(map).ToArray())
        {
            _buckle.Unbuckle(occupant, null);
            _transform.SetMapCoordinates(occupant, _transform.GetMapCoordinates(hull.Owner));
        }
        QueueDel(map);
    }
}
