using System.Linq;
using System.Numerics;
using Content.Server._Mono.Drone.Components;
using Content.Server._Mono.Drone.EntitySystems;
using Content.Server._Mono.NPC.HTN;
using Content.Server._Crescent.DroneControl;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.NPC.HTN;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Sensors;
using Content.Shared.DeviceNetwork;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class DroneWaypointTest
{
    [Test]
    public async Task BulkDatalinkUpdatesOnlyReachableLinkedDrones()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var points = server.System<DronePointSystem>();
        var control = server.System<DroneControlSystem>();

        await server.WaitAssertion(() =>
        {
            em.DeleteEntity(map.Grid);
            var carrier = MakeGrid(0);
            var console = em.SpawnAttachedTo("ComputerDroneControl", new EntityCoordinates(carrier, 0.5f, 0.5f));
            var consoleComponent = em.GetComponent<DroneControlConsoleComponent>(console);
            var first = MakeDrone(50, true);
            var second = MakeDrone(100, true);
            var remote = MakeDrone(5000, true);
            var unlinked = MakeDrone(150, false);

            var result = control.ApplyDatalinkToLinkedDrones((console, consoleComponent),
                new SensorsSetDatalinkMessage { Codes = [" test ", "RELAY"] });
            Assert.That(result, Is.EqualTo((2, 1)));
            Assert.That(first.DatalinkCodes, Is.EquivalentTo(new[] { "TEST", "RELAY" }));
            Assert.That(second.DatalinkCodes, Is.EquivalentTo(first.DatalinkCodes));
            Assert.That(remote.DatalinkCodes, Is.Empty);
            Assert.That(unlinked.DatalinkCodes, Is.Empty);

            GridSensorsComponent MakeDrone(float x, bool link)
            {
                var grid = MakeGrid(x);
                var drone = em.SpawnAttachedTo("DroneController", new EntityCoordinates(grid, 0.5f, 0.5f));
                em.RemoveComponent<ApcPowerReceiverComponent>(drone);
                if (link)
                    points.LinkPurchase(console, drone);
                return em.EnsureComponent<GridSensorsComponent>(grid);
            }

            EntityUid MakeGrid(float x)
            {
                var grid = maps.CreateGridEntity(map.MapId);
                transforms.SetLocalPosition(grid, new Vector2(x, 0));
                maps.SetTile(grid, Vector2i.Zero, new Tile(1));
                return grid;
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FollowKeepsSteeringWithoutPlayersAndTargetLossAdvancesMixedQueue()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var network = server.System<DeviceNetworkSystem>();
        var points = server.System<DronePointSystem>();
        var safety = server.System<DroneFireSafetySystem>();
        EntityUid carrier = default;
        EntityUid target = default;
        EntityUid controller = default;
        EntityUid console = default;

        void Send(DroneOrderType order, EntityCoordinates coords, bool append)
        {
            var address = em.GetComponent<DeviceNetworkComponent>(controller).Address;
            Assert.That(network.QueuePacket(console, address, new NetworkPayload
            {
                [DeviceNetworkConstants.Command] = "drone_waypoint",
                [DroneConsoleConstants.TargetCoords] = coords,
                ["waypoint_order"] = (byte) order,
                ["waypoint_append"] = append,
            }), Is.True);
        }

        await server.WaitAssertion(() =>
        {
            em.DeleteEntity(map.Grid);
            carrier = MakeGrid(Vector2.Zero);
            var drone = MakeGrid(new Vector2(300, 0));
            target = MakeGrid(new Vector2(900, 0));
            console = em.SpawnAttachedTo("ComputerDroneControlStation", new EntityCoordinates(carrier, 0.5f, 0.5f));
            controller = em.SpawnAttachedTo("DroneController", new EntityCoordinates(drone, 0.5f, 0.5f));
            em.RemoveComponent<ApcPowerReceiverComponent>(console);
            em.RemoveComponent<ApcPowerReceiverComponent>(controller);
            points.LinkPurchase(console, controller);
            Assert.That(safety.IsFriendlyInFireLine(console, drone, new MapCoordinates(new Vector2(-10, 0.5f), map.MapId),
                new MapCoordinates(new Vector2(10, 0.5f), map.MapId)), Is.True);
            Assert.That(safety.IsFriendlyInFireLine(console, drone, new MapCoordinates(new Vector2(-10, 4), map.MapId),
                new MapCoordinates(new Vector2(10, 4), map.MapId)), Is.False);
            Send(DroneOrderType.Follow, new EntityCoordinates(target, Vector2.Zero), false);
            Send(DroneOrderType.Target, new EntityCoordinates(target, Vector2.Zero), true);
            Send(DroneOrderType.Move, new EntityCoordinates(map.MapUid, new Vector2(500, 500)), true);

            EntityUid MakeGrid(Vector2 position)
            {
                var grid = maps.CreateGridEntity(map.MapId);
                transforms.SetLocalPosition(grid, position);
                maps.SetTile(grid, Vector2i.Zero, new Tile(1));
                em.EnsureComponent<ShuttleComponent>(grid);
                return grid;
            }
        });

        await server.WaitRunTicks(160);
        await server.WaitAssertion(() =>
        {
            var queue = em.GetComponent<DroneWaypointQueueComponent>(controller);
            Assert.That(queue.Waypoints.Select(x => x.Type), Is.EqualTo(new[] { DroneOrderType.Follow, DroneOrderType.Target, DroneOrderType.Move }));
            Assert.That(em.HasComponent<ActiveNPCComponent>(controller), Is.True);
            Assert.That(em.HasComponent<ShipSteererComponent>(controller), Is.True);
            em.DeleteEntity(target);
        });

        await server.WaitRunTicks(40);
        await server.WaitAssertion(() =>
        {
            var queue = em.GetComponent<DroneWaypointQueueComponent>(controller);
            Assert.That(queue.Waypoints.Select(x => x.Type), Is.EqualTo(new[] { DroneOrderType.Move }));
            Send(DroneOrderType.Move, new EntityCoordinates(map.MapUid, new Vector2(800, 800)), false);
        });

        await server.WaitRunTicks(12);
        await server.WaitAssertion(() =>
        {
            var queue = em.GetComponent<DroneWaypointQueueComponent>(controller);
            Assert.That(queue.Waypoints.Count, Is.EqualTo(1));
            Assert.That(queue.Waypoints.Peek().Coordinates.Position, Is.EqualTo(new Vector2(800, 800)));
            var htn = em.GetComponent<HTNComponent>(controller);
            Assert.That(htn.Blackboard.GetValue<EntityCoordinates>("DroneTarget").Position, Is.EqualTo(new Vector2(800, 800)));
            Send(DroneOrderType.Follow, new EntityCoordinates(carrier, Vector2.Zero), true);
            Send(DroneOrderType.Target, new EntityCoordinates(carrier, Vector2.Zero), true);
        });

        await server.WaitRunTicks(12);
        await server.WaitAssertion(() =>
        {
            var queue = em.GetComponent<DroneWaypointQueueComponent>(controller);
            Assert.That(queue.Waypoints.Select(x => x.Type), Is.EqualTo(new[] { DroneOrderType.Move, DroneOrderType.Follow }));
            Assert.That(queue.Waypoints.Last().Coordinates.EntityId, Is.EqualTo(carrier));
        });

        await pair.CleanReturnAsync();
    }
}
