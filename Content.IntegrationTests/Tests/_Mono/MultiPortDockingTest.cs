using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class MultiPortDockingTest
{
    [Test]
    public async Task PreferredDockFallsBackToNearestClearBerth()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var docking = server.System<DockingSystem>();

        await server.WaitAssertion(() =>
        {
            server.EntMan.DeleteEntity(map.Grid);
            var shuttle = maps.CreateGridEntity(map.MapId);
            var carrier = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(carrier, new Vector2(50, 50));
            maps.SetTile(shuttle, Vector2i.Zero, new Tile(1));
            for (var x = 0; x < 10; x++)
                maps.SetTile(carrier, new Vector2i(x, 0), new Tile(1));

            EntityUid Port(EntityUid grid, int x) =>
                server.EntMan.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(grid, x + 0.5f, 0.5f));

            Port(shuttle, 0);
            var nearest = Port(carrier, 1);
            var preferred = Port(carrier, 4);
            Port(carrier, 8);
            var origin = new Vector2(4.5f, 0.5f);

            var config = docking.GetDockingConfigNear(shuttle, carrier, preferred, origin);
            Assert.That(config, Is.Not.Null);
            Assert.That(config!.Docks[0].DockBUid, Is.EqualTo(preferred));

            maps.SetTile(carrier, new Vector2i(4, -1), new Tile(1));
            config = docking.GetDockingConfigNear(shuttle, carrier, preferred, origin);
            Assert.That(config, Is.Not.Null);
            Assert.That(config!.Docks[0].DockBUid, Is.EqualTo(nearest));

            var staging = config.Coordinates.Position - new Vector2(0, 20);
            Assert.That(docking.IsDockingLaneClear(shuttle, carrier, config, staging), Is.True);
            for (var y = -1; y >= -6; y--)
                maps.SetTile(carrier, new Vector2i(0, y), new Tile(1));
            maps.SetTile(carrier, new Vector2i(1, -6), new Tile(1));
            Assert.That(docking.IsDockingLaneClear(shuttle, carrier, config, staging), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelectsMatchingPortsAfterRotationAndObstruction()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var docking = server.System<DockingSystem>();

        await server.WaitAssertion(() =>
        {
            server.EntMan.DeleteEntity(map.Grid);
            var shuttle = maps.CreateGridEntity(map.MapId);
            var target = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(target, new Vector2(50, 50));
            for (var x = 0; x < 7; x++)
            {
                maps.SetTile(shuttle, new Vector2i(x, 0), new Tile(1));
                maps.SetTile(target, new Vector2i(x, 0), new Tile(1));
                maps.SetTile(target, new Vector2i(x, 1), new Tile(1));
            }

            EntityUid Port(EntityUid grid, int x, int y) =>
                server.EntMan.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(grid, x + 0.5f, y + 0.5f));

            var north = new Dictionary<EntityUid, EntityUid>();
            var south = new Dictionary<EntityUid, EntityUid>();
            var halfTurn = Angle.Zero.Opposite();
            foreach (var x in new[] { 0, 3, 6 })
            {
                var port = Port(shuttle, x, 0);
                north[port] = Port(target, x, 1);
                transforms.SetLocalRotation(north[port], halfTurn);
                south[port] = Port(target, 6 - x, 0);
            }

            var ports = docking.GetDocks(shuttle);
            Assert.That(ports, Has.Count.EqualTo(3));
            var northPose = new EntityCoordinates(target, 0, 2);
            var southPose = new EntityCoordinates(target, 7, 0);

            void Check(Dictionary<EntityUid, EntityUid> matches, EntityCoordinates pose, Angle angle, Box2 area)
            {
                var config = docking.GetDockingConfig(shuttle, target);
                Assert.That(config, Is.Not.Null);
                Assert.That(config!.TargetGrid, Is.EqualTo(target.Owner));
                Assert.That(config.Coordinates, Is.EqualTo(pose));
                Assert.That(config.Angle, Is.EqualTo(angle));
                Assert.That(config.Area, Is.EqualTo(area));
                Assert.That(config.Docks.Select(d => (d.DockAUid, d.DockBUid)),
                    Is.EqualTo(ports.Select(p => (p.Owner, matches[p.Owner]))));
            }

            Check(north, northPose, Angle.Zero, new Box2(0, 2, 7, 3));
            transforms.SetLocalRotation(target, Angle.FromDegrees(143));
            Check(south, southPose, halfTurn, new Box2(0, -1, 7, 0));
            Assert.That(docking.GetDockingConfigAt(shuttle, target, southPose, halfTurn, fallback: false), Is.Not.Null);
            maps.SetTile(target, new Vector2i(2, -1), new Tile(1));
            Assert.That(docking.GetDockingConfigAt(shuttle, target, southPose, halfTurn, fallback: false), Is.Null);
            Check(north, northPose, Angle.Zero, new Box2(0, 2, 7, 3));
        });

        await pair.CleanReturnAsync();
    }
}
