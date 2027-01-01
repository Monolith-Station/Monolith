using Content.Server._Mono.Drone.Components;
using Content.Server._Mono.Drone.EntitySystems;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Drone;
using Content.Shared.DeviceNetwork;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.DeviceNetwork.Events;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Player;
using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._Crescent.DroneControl;

public sealed partial class DroneControlSystem
{
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private DroneFireSafetySystem _droneSafety = default!;
    [Dependency] private MobStateSystem _droneMobState = default!;

    private const string WaypointPacket = "drone_waypoint";
    private const string OrderKey = "waypoint_order";
    private const string AppendKey = "waypoint_append";
    private const int WaypointLimit = 8;
    private const int SelectionLimit = 64;
    private const float WaypointTick = 0.25f;
    private float _waypointAccumulator;

    private void InitializeWaypoints()
    {
        Subs.BuiEvents<DroneControlConsoleComponent>(DroneConsoleUiKey.Key, subs =>
        {
            subs.Event<DroneWaypointMessage>(OnWaypointMessage);
            subs.Event<DroneClearWaypointsMessage>(OnClearWaypoints);
        });
        SubscribeLocalEvent<DroneControlComponent, DeviceNetworkPacketEvent>(OnPacketReceived);
        SubscribeLocalEvent<DroneControlComponent, DroneRouteChangedEvent>(OnRouteChanged);
    }

    private void OnWaypointMessage(Entity<DroneControlConsoleComponent> console, ref DroneWaypointMessage args)
    {
        if (args.SelectedDrones.Count is 0 or > SelectionLimit || !_power.IsPowered(console) ||
            !TryGetEntity(args.Target.NetEntity, out var target) || !float.IsFinite(args.Target.X) || !float.IsFinite(args.Target.Y) ||
            args.Order is not (DroneOrderType.Move or DroneOrderType.Target or DroneOrderType.Follow))
            return;

        var position = args.Target.Position;
        if (args.Order != DroneOrderType.Move)
        {
            if (!TryComp<MapGridComponent>(target, out var grid) || HasComp<MapComponent>(target))
                return;

            position = TryComp<PhysicsComponent>(target, out var body) ? body.LocalCenter : grid.LocalAABB.Center;
        }

        var coords = new EntityCoordinates(target.Value, position);
        if (!coords.TryDistance(EntityManager, Transform(console).Coordinates, out var distance) ||
            distance > (console.Comp.MaxOrderRadius ?? float.MaxValue))
        {
            _popup.PopupEntity(Loc.GetString("drone-control-out-of-range"), console);
            return;
        }

        if (!_dronePoints.CanIssueOrders(console))
        {
            _popup.PopupEntity(Loc.GetString("drone-point-orders-unavailable"), console);
            return;
        }

        if (args.Order == DroneOrderType.Move)
            coords = _transform.ToCoordinates(_transform.ToMapCoordinates(coords));

        var payload = new NetworkPayload
        {
            [DeviceNetworkConstants.Command] = WaypointPacket,
            [DroneConsoleConstants.TargetCoords] = coords,
            [OrderKey] = (byte) args.Order,
            [AppendKey] = args.Append,
        };

        var refusedFriendly = false;
        foreach (var drone in _deviceList.GetDeviceList(console).Values)
        {
            if (!args.SelectedDrones.Contains(GetNetEntity(drone)) || !IsDroneLinked(console, drone) ||
                !TryComp<DeviceNetworkComponent>(drone, out var network))
                continue;

            if (args.Order == DroneOrderType.Target && Transform(drone).GridUid is { } droneGrid &&
                _droneSafety.IsFriendly(console, droneGrid, coords.EntityId))
            {
                refusedFriendly = true;
                continue;
            }

            _deviceNetwork.QueuePacket(console, network.Address, payload);
        }

        if (refusedFriendly)
            _popup.PopupEntity(Loc.GetString("drone-control-friendly-target"), console);
    }

    private bool IsDroneLinked(Entity<DroneControlConsoleComponent> console, EntityUid drone)
    {
        return !TerminatingOrDeleted(drone) && HasComp<DroneControlComponent>(drone) &&
            _deviceList.ContainsDevice(console, drone) &&
            TryComp<TransformComponent>(drone, out var xform) && xform.GridUid != null &&
            Transform(console).Coordinates.TryDistance(EntityManager, xform.Coordinates, out var distance) &&
            distance <= (console.Comp.MaxOrderRadius ?? float.MaxValue);
    }

    private void OnPacketReceived(Entity<DroneControlComponent> drone, ref DeviceNetworkPacketEvent args)
    {
        if (!args.Data.TryGetValue(DeviceNetworkConstants.Command, out string? cmd) || cmd != WaypointPacket ||
            !args.Data.TryGetValue(DroneConsoleConstants.TargetCoords, out EntityCoordinates coords) ||
            !args.Data.TryGetValue(OrderKey, out byte kind) || !args.Data.TryGetValue(AppendKey, out bool append) ||
            !TryComp<DroneControlConsoleComponent>(args.Sender, out var console) ||
            !IsDroneLinked((args.Sender, console), drone) || !_power.IsPowered(args.Sender) || !CanRunWaypoint(drone) ||
            !TryComp<HTNComponent>(drone, out var htn))
            return;

        var order = (DroneOrderType) kind;
        if (order is not (DroneOrderType.Move or DroneOrderType.Target or DroneOrderType.Follow) ||
            Transform(drone).GridUid is not { } droneGrid || !coords.IsValid(EntityManager) ||
            order != DroneOrderType.Move && (droneGrid == coords.EntityId || !HasComp<MapGridComponent>(coords.EntityId) || HasComp<MapComponent>(coords.EntityId)) ||
            order == DroneOrderType.Target && _droneSafety.IsFriendly(args.Sender, droneGrid, coords.EntityId) ||
            !coords.TryDistance(EntityManager, Transform(drone).Coordinates, out _))
            return;

        if ((append && HasComp<DroneBerthingComponent>(drone)) || !_berthing.TryInterrupt(drone))
            return;

        var queue = EnsureComp<DroneWaypointQueueComponent>(drone);
        if (!append)
            queue.Waypoints.Clear();
        if (queue.Waypoints.Count >= WaypointLimit)
        {
            _popup.PopupEntity(Loc.GetString("drone-control-waypoint-full"), args.Sender);
            return;
        }

        queue.Waypoints.Enqueue((order, coords, args.Sender));
        if (queue.Waypoints.Count == 1)
            StartWaypoint(drone, htn, queue);
        PublishWaypointState(drone);
    }

    private void OnClearWaypoints(Entity<DroneControlConsoleComponent> console, ref DroneClearWaypointsMessage args)
    {
        if (args.SelectedDrones.Count is 0 or > SelectionLimit || !_power.IsPowered(console))
            return;

        foreach (var drone in _deviceList.GetDeviceList(console).Values)
        {
            if (!args.SelectedDrones.Contains(GetNetEntity(drone)) || !IsDroneLinked(console, drone))
                continue;

            _berthing.TryInterrupt(drone);
            if (TryComp<DroneControlComponent>(drone, out var control) && TryComp<HTNComponent>(drone, out var htn) &&
                RemComp<DroneWaypointQueueComponent>(drone))
                CancelWaypoint((drone, control), htn);
            PublishWaypointState(drone);
        }
    }

    private bool CanRunWaypoint(EntityUid drone)
    {
        return _power.IsPowered(drone) && !HasComp<ActorComponent>(drone) &&
            !(TryComp<MindContainerComponent>(drone, out var mind) && mind.HasMind) && !_droneMobState.IsIncapacitated(drone);
    }

    private void StartWaypoint(Entity<DroneControlComponent> drone, HTNComponent htn, DroneWaypointQueueComponent queue)
    {
        queue.Elapsed = 0;
        queue.TimeOnTarget = 0;
        CancelWaypoint(drone, htn);
        if (queue.Waypoints.Count == 0 || !CanRunWaypoint(drone) || !queue.Waypoints.TryPeek(out var waypoint))
        {
            RemComp<DroneWaypointQueueComponent>(drone);
            return;
        }

        htn.Blackboard.SetValue(drone.Comp.OrderKey, waypoint.Type switch
        {
            DroneOrderType.Follow => "drone_cmd_follow",
            DroneOrderType.Target => DroneConsoleConstants.CommandTarget,
            _ => DroneConsoleConstants.CommandMove,
        });
        htn.Blackboard.SetValue(drone.Comp.TargetKey, waypoint.Coordinates);
        _npc.WakeNPC(drone, htn);
    }

    private void CancelWaypoint(Entity<DroneControlComponent> drone, HTNComponent htn)
    {
        _htn.InterruptPlan(htn);
        htn.Blackboard.Remove<string>(drone.Comp.OrderKey);
        htn.Blackboard.Remove<EntityCoordinates>(drone.Comp.TargetKey);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _waypointAccumulator += frameTime;
        if (_waypointAccumulator < WaypointTick)
            return;

        var elapsed = _waypointAccumulator;
        _waypointAccumulator = 0;
        var drones = EntityQueryEnumerator<DroneWaypointQueueComponent, DroneControlComponent, HTNComponent, TransformComponent>();
        while (drones.MoveNext(out var uid, out var queue, out var control, out var htn, out var xform))
        {
            if (!queue.Waypoints.TryPeek(out var order))
                continue;

            queue.Elapsed += elapsed;
            var hasTarget = xform.GridUid is { } grid && !TerminatingOrDeleted(order.Coordinates.EntityId) &&
                Transform(grid).Coordinates.TryDistance(EntityManager, order.Coordinates, out _);
            var finish = !hasTarget || !CanRunWaypoint(uid) ||
                !_deviceList.ContainsDevice(order.Console, uid);

            if (!finish && xform.GridUid is { } ship &&
                Transform(ship).Coordinates.TryDistance(EntityManager, order.Coordinates, out var distance))
            {
                if (order.Type == DroneOrderType.Move)
                {
                    finish = queue.Elapsed >= control.ApproachTimeout ||
                        !htn.Blackboard.TryGetValue<EntityCoordinates>(control.TargetKey, out _, EntityManager) || distance <= 15f &&
                        TryComp<PhysicsComponent>(ship, out var physics) && physics.LinearVelocity.LengthSquared() <= 0.01f;
                }
                else
                {
                    var attack = order.Type == DroneOrderType.Target;
                    if (distance <= (attack ? 300f : 150f))
                        queue.TimeOnTarget += elapsed;
                    if (queue.Waypoints.Count > 1)
                        finish = queue.TimeOnTarget >= (attack ? control.AttackDwell : control.FollowDwell) ||
                            queue.Elapsed >= control.ApproachTimeout;
                }
            }

            if (!finish)
                continue;

            queue.Waypoints.Dequeue();
            StartWaypoint((uid, control), htn, queue);
            PublishWaypointState(uid);
        }
    }

    private void OnRouteChanged(Entity<DroneControlComponent> drone, ref DroneRouteChangedEvent args)
    {
        PublishWaypointState(drone);
    }

    private DroneWaypointStateMessage BuildWaypointState(EntityUid drone)
    {
        var waypoints = new List<DroneWaypoint>();
        if (TryComp<DroneWaypointQueueComponent>(drone, out var queue))
        {
            foreach (var (kind, coords, _) in queue.Waypoints)
            {
                if (!Exists(coords.EntityId))
                    continue;

                NetCoordinates? lastKnown = null;
                if (kind != DroneOrderType.Move)
                    lastKnown = GetNetCoordinates(_transform.ToCoordinates(_transform.ToMapCoordinates(coords)));
                waypoints.Add(new DroneWaypoint(kind, GetNetCoordinates(coords), lastKnown));
            }
        }
        else
        {
            _berthing.AddRouteWaypoints(drone, waypoints);
        }

        return new DroneWaypointStateMessage(GetNetEntity(drone), waypoints);
    }

    private void PublishWaypointState(EntityUid drone)
    {
        if (!TryComp<DeviceNetworkComponent>(drone, out var device))
            return;

        DroneWaypointStateMessage? state = null;
        foreach (var console in device.DeviceLists)
        {
            if (HasComp<DroneControlConsoleComponent>(console) && _ui.IsUiOpen(console, DroneConsoleUiKey.Key))
                _ui.ServerSendUiMessage(console, DroneConsoleUiKey.Key, state ??= BuildWaypointState(drone));
        }
    }
}
