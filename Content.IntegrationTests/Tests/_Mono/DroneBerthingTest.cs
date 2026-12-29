using System.Numerics;
using Content.Server._Mono.Drone.Components;
using Content.Server._Mono.Drone.EntitySystems;
using Content.Server._Mono.NPC.HTN;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class DroneBerthingTest
{
    [Test]
    public async Task PurchaseRespectsPoweredCapacityAndRoundsTileCostUp()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var points = server.System<DronePointSystem>();

        await server.WaitAssertion(() =>
        {
            em.DeleteEntity(map.Grid);
            var carrier = maps.CreateGridEntity(map.MapId);
            var linked = maps.CreateGridEntity(map.MapId);
            var purchased = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(linked, new Vector2(0, 10));
            transforms.SetLocalPosition(purchased, new Vector2(0, -10));
            maps.SetTile(carrier, Vector2i.Zero, new Tile(1));
            maps.SetTile(carrier, new Vector2i(1, 0), new Tile(1));
            maps.SetTile(purchased, Vector2i.Zero, new Tile(1));
            for (var x = 0; x < 90; x++)
                maps.SetTile(linked, new Vector2i(x, 0), new Tile(1));

            var console = em.SpawnAttachedTo("ComputerDroneControl", new EntityCoordinates(carrier, 0.5f, 0.5f));
            var capacity = em.SpawnAttachedTo("DronePointServerLow", new EntityCoordinates(carrier, 1.5f, 0.5f));
            em.RemoveComponent<ApcPowerReceiverComponent>(capacity);
            var existing = em.SpawnAttachedTo("DroneController", new EntityCoordinates(linked, 0.5f, 0.5f));
            var controller = em.SpawnAttachedTo("DroneController", new EntityCoordinates(purchased, 0.5f, 0.5f));
            points.LinkPurchase(console, existing);

            Assert.That(points.TryPreparePurchase(carrier, purchased, out var selected, out var selectedController), Is.True);
            Assert.That(selected, Is.EqualTo(console));
            Assert.That(selectedController, Is.EqualTo(controller));

            maps.SetTile(linked, new Vector2i(90, 0), new Tile(1));
            Assert.That(points.TryPreparePurchase(carrier, purchased, out _, out _), Is.False);

            em.DeleteEntity(capacity);
            Assert.That(points.TryPreparePurchase(carrier, purchased, out _, out _), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ReturnHandsOffToTheDockAndWakesUponUndocking()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var docking = server.System<DockingSystem>();
        var berthing = server.System<DroneBerthingSystem>();

        await server.WaitAssertion(() =>
        {
            em.DeleteEntity(map.Grid);
            var carrier = maps.CreateGridEntity(map.MapId);
            var drone = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(drone, new Vector2(0, -40));
            em.EnsureComponent<ShuttleComponent>(drone);
            for (var y = 0; y < 2; y++)
            {
                maps.SetTile(carrier, new Vector2i(0, y), new Tile(1));
                maps.SetTile(drone, new Vector2i(0, y), new Tile(1));
            }

            var console = em.SpawnAttachedTo("ComputerDroneControl", new EntityCoordinates(carrier, 0.5f, 1.5f));
            var controller = em.SpawnAttachedTo("DroneController", new EntityCoordinates(drone, 0.5f, 1.5f));
            em.RemoveComponent<ApcPowerReceiverComponent>(controller);
            var carrierPort = em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(carrier, 0.5f, 0.5f));
            var dronePort = em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(drone, 0.5f, 0.5f));
            var droneDock = em.GetComponent<DockingComponent>(dronePort);
            var carrierDock = em.GetComponent<DockingComponent>(carrierPort);

            Assert.That(berthing.TryReturn(console, controller), Is.True);
            var state = em.GetComponent<DroneBerthingComponent>(controller);
            Assert.That(Vector2.Distance(state.Staging, state.Berth), Is.EqualTo(20f).Within(0.001f));
            Assert.That(em.HasComponent<ActiveNPCComponent>(controller), Is.False);

            em.GetComponent<ShipSteererComponent>(controller).Status = ShipSteeringStatus.InRange;
            berthing.Update(0);
            Assert.That(state.FinalApproach, Is.True);

            transforms.SetLocalRotation(drone, state.Rotation);
            transforms.SetLocalPosition(drone, state.Berth);
            berthing.Update(0);
            Assert.That(droneDock.DockedWith, Is.EqualTo(carrierPort));
            Assert.That(em.HasComponent<ShipSteererComponent>(controller), Is.False);
            Assert.That(em.HasComponent<ActiveNPCComponent>(controller), Is.False);

            docking.Undock((carrierPort, carrierDock));
            Assert.That(em.HasComponent<DroneBerthingComponent>(controller), Is.False);
            Assert.That(em.HasComponent<ActiveNPCComponent>(controller), Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
