using System.Linq;
using System.Numerics;
using Content.Server._Mono.Drone.Components;
using Content.Server._Mono.NPC.HTN;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.Physics.Controllers;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Server.Shuttles.Systems;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Drone;
using Content.Shared._NF.Shuttles.Events;
using Content.Shared.Popups;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.Drone.EntitySystems;

public sealed partial class DroneBerthingSystem : EntitySystem
{
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private ShipSteeringSystem _steering = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    private Dictionary<EntityUid, EntityUid> _reservations = new();
    private Dictionary<EntityUid, EntityUid> _parked = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<DroneBerthingComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DroneBerthingComponent, PilotedShuttleRelayedEvent<StartCollideEvent>>(OnCollision);
        SubscribeLocalEvent<UndockEvent>(OnUndock);
    }

    public bool TryReturn(EntityUid console, EntityUid controller)
    {
        if (HasComp<DroneBerthingComponent>(controller) || !TryComp<DroneDockingComponent>(controller, out var settings) ||
            !HasComp<HTNComponent>(controller) || !_power.IsPowered(controller) ||
            Transform(controller) is not { Anchored: true, GridUid: { } drone } droneXform ||
            Transform(console).GridUid is not { } carrier || drone == carrier ||
            !HasComp<ShuttleComponent>(drone) || droneXform.MapUid != Transform(console).MapUid)
            return false;

        var droneDocks = _docking.GetDocks(drone);
        if (droneDocks.Any(dock => dock.Comp.Docked))
            return false;

        var currentPosition = _xform.GetWorldPosition(drone);
        var carrierDocks = _docking.GetDocks(carrier);
        foreach (var berth in carrierDocks.OrderBy(dock => Vector2.DistanceSquared(_xform.GetWorldPosition(dock.Owner), currentPosition)))
        {
            if (berth.Comp.Docked || _reservations.ContainsKey(berth) || !IsAirlock(berth) || !_docking.CanShuttleDock(carrier, berth.Comp))
                continue;

            foreach (var port in droneDocks)
            {
                if (!IsAirlock(port) || !_docking.CanShuttleDock(drone, port.Comp) ||
                    Math.Abs(Transform(port).LocalRotation.Reduced().Theta) > 0.1 ||
                    _docking.GetDockingConfig(drone, carrier, port, port.Comp, berth, berth.Comp) is not { } config)
                    continue;

                var outward = Transform(berth).LocalRotation.ToWorldVec();
                var staging = config.Coordinates.Position + outward * settings.StagingDistance;
                if (!_docking.IsDockingLaneClear(drone, carrier, config, staging))
                    continue;

                var state = AddComp<DroneBerthingComponent>(controller);
                state.Drone = drone;
                state.Carrier = carrier;
                state.CarrierPort = berth;
                state.DronePort = port;
                state.Console = console;
                state.Staging = staging;
                state.Berth = config.Coordinates.Position;
                state.Rotation = config.Angle;
                state.TimeLeft = settings.Timeout;
                _reservations.Add(berth, controller);

                _npc.SleepNPC(controller);
                if (TryComp<DroneControlComponent>(controller, out var control) && TryComp<HTNComponent>(controller, out var htn))
                {
                    _htn.InterruptPlan(htn);
                    htn.Blackboard.Remove<string>(control.OrderKey);
                    htn.Blackboard.Remove<EntityCoordinates>(control.TargetKey);
                }

                if (SetDestination(controller, state, settings))
                    return true;

                RemComp<DroneBerthingComponent>(controller);
                _npc.WakeNPC(controller);
                return false;
            }
        }

        return false;
    }

    public bool TryInterrupt(EntityUid controller)
    {
        if (!TryComp<DroneBerthingComponent>(controller, out var state))
            return true;

        if (state.Docked)
            return false;

        RemComp<DroneBerthingComponent>(controller);
        _npc.WakeNPC(controller);
        return true;
    }

    private static bool IsAirlock(Entity<DockingComponent> dock) => (dock.Comp.DockType & DockType.Airlock) != DockType.None;

    private bool SetDestination(EntityUid controller, DroneBerthingComponent state, DroneDockingComponent settings)
    {
        var destination = state.FinalApproach ? state.Berth : state.Staging;
        var align = true;
        if (!state.FinalApproach && TryComp<DroneDockRouteComponent>(state.CarrierPort, out var route) &&
            state.NextWaypoint < route.Waypoints.Count)
        {
            var port = Transform(state.CarrierPort);
            destination = port.LocalPosition + port.LocalRotation.RotateVec(route.Waypoints[state.NextWaypoint]);
            align = false;
        }

        var steer = _steering.Steer(controller, new EntityCoordinates(state.Carrier, destination));
        if (steer == null)
            return false;

        steer.Status = ShipSteeringStatus.Moving;
        steer.ApproachSpeed = state.FinalApproach ? Math.Max(0.1f, settings.ApproachSpeed) : null;
        steer.InRangeRotation = align ? _xform.GetWorldRotation(state.Carrier) + state.Rotation + Angle.FromDegrees(180) : null;
        steer.Range = 0.75f;
        steer.InRangeMaxSpeed = 0.5f;
        steer.NoFinish = state.FinalApproach;
        steer.FinishOnCollide = false;
        return true;
    }

    public override void Update(float frameTime)
    {
        var returning = EntityQueryEnumerator<DroneBerthingComponent, DroneDockingComponent, TransformComponent>();
        while (returning.MoveNext(out var uid, out var state, out var settings, out var xform))
        {
            if (state.Docked)
                continue;

            state.TimeLeft -= frameTime;
            if (state.TimeLeft <= 0f || !xform.Anchored || xform.GridUid != state.Drone || !_power.IsPowered(uid) ||
                !TryComp<TransformComponent>(state.CarrierPort, out var berthXform) || !berthXform.Anchored ||
                berthXform.GridUid != state.Carrier || berthXform.MapUid != xform.MapUid ||
                !TryComp<TransformComponent>(state.DronePort, out var portXform) || !portXform.Anchored || portXform.GridUid != state.Drone ||
                !TryComp<DockingComponent>(state.CarrierPort, out var berth) || berth.Docked ||
                !TryComp<DockingComponent>(state.DronePort, out var port) || port.Docked ||
                !_docking.CanShuttleDock(state.Carrier, berth) || !_docking.CanShuttleDock(state.Drone, port) ||
                !TryComp<ShipSteererComponent>(uid, out var steer))
            {
                Abort(uid, state);
                continue;
            }

            if (steer.InRangeRotation != null)
                steer.InRangeRotation = _xform.GetWorldRotation(state.Carrier) + state.Rotation + Angle.FromDegrees(180);

            if (!state.FinalApproach)
            {
                if (steer.Status != ShipSteeringStatus.InRange)
                    continue;

                if (TryComp<DroneDockRouteComponent>(state.CarrierPort, out var route) && state.NextWaypoint < route.Waypoints.Count)
                    state.NextWaypoint++;
                else
                {
                    var config = _docking.GetDockingConfig(state.Drone, state.Carrier, state.DronePort, port, state.CarrierPort, berth);
                    if (config == null || !_docking.IsDockingLaneClear(state.Drone, state.Carrier, config, state.Staging))
                    {
                        Abort(uid, state);
                        continue;
                    }

                    state.FinalApproach = true;
                }

                if (!SetDestination(uid, state, settings))
                    Abort(uid, state);
                else
                    RaiseRouteChanged(uid);
                continue;
            }

            if (!TryComp<PhysicsComponent>(state.Drone, out var body) || !TryComp<PhysicsComponent>(state.Carrier, out var carrierBody))
            {
                Abort(uid, state);
                continue;
            }

            var droneVelocity = _physics.GetLinearVelocity(state.Drone, portXform.LocalPosition, body);
            var carrierVelocity = _physics.GetLinearVelocity(state.Carrier, berthXform.LocalPosition, carrierBody);
            if ((droneVelocity - carrierVelocity).Length() > Math.Max(0.1f, settings.ApproachSpeed) ||
                !_docking.CanDock((state.DronePort, port), (state.CarrierPort, berth)))
                continue;

            _steering.Stop(uid);
            _docking.Dock((state.DronePort, port), (state.CarrierPort, berth));
            if (port.DockedWith != state.CarrierPort)
            {
                Abort(uid, state);
                continue;
            }

            state.Docked = true;
            _parked[state.Drone] = uid;
            _reservations.Remove(state.CarrierPort);
            RaiseRouteChanged(uid);
        }
    }

    public void AddRouteWaypoints(EntityUid controller, List<DroneWaypoint> waypoints)
    {
        if (!TryComp<DroneBerthingComponent>(controller, out var state) || state.Docked || !Exists(state.Carrier))
            return;

        if (!state.FinalApproach)
        {
            if (TryComp<DroneDockRouteComponent>(state.CarrierPort, out var route) &&
                TryComp<TransformComponent>(state.CarrierPort, out var port))
            {
                for (var i = state.NextWaypoint; i < route.Waypoints.Count; i++)
                {
                    var point = port.LocalPosition + port.LocalRotation.RotateVec(route.Waypoints[i]);
                    waypoints.Add(new DroneWaypoint(DroneOrderType.Return, GetNetCoordinates(new EntityCoordinates(state.Carrier, point))));
                }
            }

            waypoints.Add(new DroneWaypoint(DroneOrderType.Return, GetNetCoordinates(new EntityCoordinates(state.Carrier, state.Staging))));
        }

        waypoints.Add(new DroneWaypoint(DroneOrderType.Return, GetNetCoordinates(new EntityCoordinates(state.Carrier, state.Berth))));
    }

    private void RaiseRouteChanged(EntityUid controller)
    {
        if (TerminatingOrDeleted(controller))
            return;

        var ev = new DroneRouteChangedEvent();
        RaiseLocalEvent(controller, ref ev);
    }

    private void OnCollision(Entity<DroneBerthingComponent> ent, ref PilotedShuttleRelayedEvent<StartCollideEvent> args)
    {
        if (!ent.Comp.Docked && HasComp<MapGridComponent>(args.Args.OtherEntity))
            ent.Comp.TimeLeft = 0f;
    }

    private void Abort(EntityUid controller, DroneBerthingComponent state)
    {
        if (TryComp<PhysicsComponent>(state.Drone, out var body) && TryComp<ShuttleComponent>(state.Drone, out var shuttle) &&
            TryComp<TransformComponent>(state.Drone, out var xform))
            _shuttle.SetInertiaDampening(state.Drone, body, shuttle, xform, InertiaDampeningMode.Dampen);

        if (Exists(state.Console))
            _popup.PopupEntity(Loc.GetString("drone-control-return-aborted"), state.Console, PopupType.Medium);
        TryInterrupt(controller);
    }

    private void OnShutdown(EntityUid uid, DroneBerthingComponent component, ComponentShutdown args)
    {
        if (_reservations.TryGetValue(component.CarrierPort, out var reservedBy) && reservedBy == uid)
            _reservations.Remove(component.CarrierPort);
        if (_parked.TryGetValue(component.Drone, out var parked) && parked == uid)
            _parked.Remove(component.Drone);
        _steering.Stop(uid);
        component.Docked = true;
        RaiseRouteChanged(uid);
    }

    private void OnUndock(UndockEvent args)
    {
        WakeAfterUndock(args.GridAUid, args.GridBUid);
        WakeAfterUndock(args.GridBUid, args.GridAUid);
    }

    private void WakeAfterUndock(EntityUid grid, EntityUid carrier)
    {
        if (!_parked.TryGetValue(grid, out var controller) || !TryComp<DroneBerthingComponent>(controller, out var state) ||
            state.Carrier != carrier || !TryComp<DockingComponent>(state.DronePort, out var port) || port.Docked)
            return;

        RemComp<DroneBerthingComponent>(controller);
        if (!TerminatingOrDeleted(controller))
            _npc.WakeNPC(controller);
    }
}
