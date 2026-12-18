using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._Mono.Administration;
using Content.Server._Mono.NPC.HTN;
using Content.Server.EUI;
using Content.Server.NPC.HTN;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Server.Warps;
using Content.Shared._Mono.Administration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class ShipBattleTest
{
    [Test]
    public async Task SetupAndReturn()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var battles = server.System<ShipBattleSystem>();
        var session = pair.Player!;
        EntityUid battleMap = default;
        EntityUid player = default;
        var cores = new List<EntityUid>();
        EntityUid[] QuakeCores(EntityUid? mapUid) => entities.AllEntities<HTNComponent>()
            .Where(e => server.Transform(e.Owner).MapUid == mapUid && server.MetaData(e.Owner).EntityPrototype?.ID == "NpcDroneAiQuake")
            .Select(e => e.Owner).ToArray();
        Vector2 Center(EntityUid grid)
        {
            var center = entities.GetComponent<MapGridComponent>(grid).LocalAABB.Center;
            return server.System<SharedTransformSystem>().ToWorldPosition(new EntityCoordinates(grid, center));
        }

        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<EuiManager>().OpenEui(new ShipBattleEui(), session);
            player = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(session, player);
            var request = new StartShipBattle
            {
                PlayerShip = "Wolfsnake",
                Enemies = { ("Wolfsnake", "NpcStationAiAttacker", 0, 500), ("Mock", "NpcStationAiRammer", 0, 750) },
            };
            Assert.That(battles.Start(session, request), Is.Null);
            var xform = server.Transform(player);
            battleMap = xform.MapUid!.Value;
            Assert.That(battleMap, Is.Not.EqualTo(server.Transform(map.Grid).MapUid));
            Assert.That(entities.EntityQuery<WarpPointComponent, TransformComponent>()
                .Any(t => t.Item2.Coordinates == xform.Coordinates), Is.True);
            foreach (var (_, core, _, range) in request.Enemies)
            {
                var uid = entities.AllEntities<HTNComponent>().Single(e =>
                    server.MetaData(e.Owner).EntityPrototype?.ID == core && server.Transform(e.Owner).MapUid == battleMap).Owner;
                cores.Add(uid);
                var enemy = server.Transform(uid);
                var separation = Center(enemy.GridUid!.Value) - Center(xform.GridUid!.Value);
                Assert.That(separation.Length(), Is.EqualTo(range).Within(0.1));
                Assert.That(enemy.Anchored, Is.True);
                Assert.That(enemy.GridUid, Is.Not.EqualTo(xform.GridUid));
                Assert.That(entities.EntityQuery<ShuttleConsoleComponent, TransformComponent>()
                    .Any(t => t.Item2.GridUid == enemy.GridUid), Is.False);
                Assert.That(entities.EntityQuery<ShipNpcTargetComponent, TransformComponent>()
                    .Any(t => t.Item2.GridUid == enemy.GridUid), Is.False);
            }
            request.Enemies.Add(("Mock", "MobHuman", 0, 500));
            Assert.That(battles.Start(session, request), Is.Not.Null);
            request.Enemies[^1] = ("Mock", "NpcDroneAiQuake", -1, 500);
            Assert.That(battles.Start(session, request), Is.Not.Null);
            request.Enemies[^1] = ("Mock", "NpcDroneAiQuake", 5, 0);
            Assert.That(battles.Start(session, request), Is.Not.Null);
            Assert.That(xform.MapUid, Is.EqualTo(battleMap));
        });
        await pair.RunTicksSync(60);
        await server.WaitAssertion(() =>
        {
            var power = server.System<PowerReceiverSystem>();
            foreach (var core in cores)
                Assert.That(power.IsPowered(core), Is.True, server.MetaData(core).EntityName);

            var replacement = new StartShipBattle
            {
                PlayerShip = "Mock",
                Enemies = { ("Mock", "NpcDroneAiQuake", 1, 900) },
            };
            Assert.That(battles.Start(session, replacement), Is.Null);
            var xform = server.Transform(player);
            Assert.That(xform.MapUid, Is.Not.EqualTo(battleMap));
            Assert.That(entities.EntityQuery<ShuttleConsoleComponent, TransformComponent>()
                .Any(t => t.Item2.GridUid == xform.GridUid), Is.True);
            Assert.That(QuakeCores(xform.MapUid), Is.Empty);
            server.System<SharedTransformSystem>().SetWorldPosition(xform.GridUid!.Value, new Vector2(100, 0));
        });
        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate + 2);
        await server.WaitAssertion(() =>
        {
            var xform = server.Transform(player);
            var delayed = QuakeCores(xform.MapUid).Single();
            var enemy = server.Transform(delayed).GridUid!.Value;
            var offset = Center(enemy) - Center(xform.GridUid!.Value);
            Assert.That(offset.Length(), Is.EqualTo(900).Within(2));
            Assert.That(battles.End(session), Is.Null);
            Assert.That(xform.Coordinates, Is.EqualTo(map.GridCoords));
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() => Assert.That(entities.EntityExists(battleMap), Is.False));
        await pair.CleanReturnAsync();
    }
}
