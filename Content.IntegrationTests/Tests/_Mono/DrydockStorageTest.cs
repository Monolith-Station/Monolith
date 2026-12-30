using System.Linq;
using Content.Server._Mono.Sector.Drydock;
using Content.Server.Storage.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class DrydockStorageTest
{
    [Test]
    public async Task StockSaturnArmamentsRoundTrip()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var drydock = server.System<DrydockSystem>();
            ProtoId<VesselPrototype> saturn = "Saturn";
            var vessel = server.ProtoMan.Index(saturn);
            Assert.That(drydock.TryGetLoadingMap(vessel, out var mapped));
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(map.MapId, vessel.ShuttlePath, out var grid));
            var ship = grid!.Value.Owner;
            Assert.That(drydock.TryCaptureArmaments(ship, mapped!, out var arms, out _, out var error), Is.True, error);
            var spares = arms.Where(arm => arm.Key.Path.StartsWith("storage/", StringComparison.Ordinal)).ToArray();
            Assert.That(spares.Count(arm => arm.Key.Host == "CrateAmmoBoxTrident" && arm.Item?.Proto == "Asm220TorpedoHE"), Is.EqualTo(32));
            Assert.That(spares.Count(arm => arm.Key.Host == "CrateAmmoBoxTridentSACLOS" && arm.Item?.Proto == "Asm220TorpedoHESACLOS"), Is.EqualTo(16));
            Assert.That(spares.GroupBy(arm => (arm.Key.X, arm.Key.Y)).All(group => group.Count() == 4));
            server.EntMan.DeleteEntity(ship);
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(map.MapId, vessel.ShuttlePath, out grid));
            var fresh = grid!.Value.Owner;
            Assert.That(drydock.TryApplyArmaments(fresh, arms, out error), Is.True, error);
            Assert.That(drydock.TryCaptureArmaments(fresh, mapped!, out var restored, out _, out error), Is.True, error);
            Assert.That(restored.Select(arm => (arm.Key, arm.Item?.Proto)), Is.EquivalentTo(arms.Select(arm => (arm.Key, arm.Item?.Proto))));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EmptyCratesDontClaimLoadedCratePositions()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var drydock = server.System<DrydockSystem>();
            ProtoId<VesselPrototype> paladin = "Paladin";
            Assert.That(drydock.TryGetLoadingMap(server.ProtoMan.Index(paladin), out var mapped));
            const string host = "CrateFoodMRE";
            var tile = mapped!.Storage[host].Single();
            server.System<SharedMapSystem>().SetTile(map.Grid, tile, map.Tile.Tile);
            var coords = new EntityCoordinates(map.Grid, tile.X + 0.5f, tile.Y + 0.5f);
            entities.SpawnAttachedTo(host, coords);
            var loaded = entities.SpawnAttachedTo(host, coords);
            var round = entities.SpawnAttachedTo("20mmCartridge", coords);
            Assert.That(server.System<SharedEntityStorageSystem>().Insert(round, loaded));
            Assert.That(drydock.TryCaptureArmaments(map.Grid.Owner, mapped, out var arms, out _, out var error), Is.True, error);
            Assert.That(arms.Single().Key, Is.EqualTo(new LoadKey("spare", tile.X, tile.Y, host, "storage/0")));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GroupedLockerStockReservesOneWelder()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            ProtoId<VesselPrototype> dagger = "Dagger";
            Assert.That(server.System<DrydockSystem>().TryGetLoadingMap(server.ProtoMan.Index(dagger), out var mapped));
            const string locker = "LockerWeldingSuppliesFilled";
            var storage = server.EntMan.SpawnAttachedTo(locker, map.GridCoords);
            var capacity = server.EntMan.GetComponent<EntityStorageComponent>(storage).Capacity;
            Assert.That(mapped!.SpareCapacity[locker], Is.EqualTo(capacity - 6));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MovedCrateReservesRoomForStockBeforeDeposit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var drydock = server.System<DrydockSystem>();
            ProtoId<VesselPrototype> paladin = "Paladin";
            var vessel = server.ProtoMan.Index(paladin);
            Assert.That(drydock.TryGetLoadingMap(vessel, out var mapped));
            const string host = "CrateFoodMRE";
            var crate = entities.SpawnAttachedTo(host, map.GridCoords);
            var storage = entities.GetComponent<EntityStorageComponent>(crate);
            var stock = storage.Contents.ContainedEntities.ToArray();
            Assert.That(stock, Is.Not.Empty);
            foreach (var item in stock)
                entities.DeleteEntity(item);
            var containers = server.System<SharedEntityStorageSystem>();
            var free = storage.Capacity - stock.Length;
            for (var i = 0; i < free; i++)
                Assert.That(containers.Insert(entities.SpawnAttachedTo("20mmCartridge", map.GridCoords), crate, storage));
            Assert.That(drydock.TryCaptureArmaments(map.Grid.Owner, mapped!, out var arms, out _, out var error), Is.True, error);
            Assert.That(arms, Has.Count.EqualTo(free));
            var tile = mapped!.Storage[host].Single();
            Assert.That(arms.All(arm => arm.Key.X == tile.X && arm.Key.Y == tile.Y));
            Assert.That(containers.Insert(entities.SpawnAttachedTo("20mmCartridge", map.GridCoords), crate, storage));
            Assert.That(drydock.TryCaptureArmaments(map.Grid.Owner, mapped, out _, out _, out error), Is.False);
            Assert.That(error, Is.EqualTo("drydock-ammo-storage-full"));
            Assert.That(storage.Contents.Count, Is.EqualTo(free + 1));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RestockedCrateKeepsItsContentsAndLeavesOnlyOverflowOnItsTile()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            const string host = "CrateFoodMRE";
            var coords = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var crate = entities.SpawnAttachedTo(host, coords);
            var storage = entities.GetComponent<EntityStorageComponent>(crate);
            var stock = storage.Contents.ContainedEntities.ToArray();
            Assert.That(stock, Is.Not.Empty);

            var free = storage.Capacity - stock.Length;
            var round = new LoadItem { Proto = "20mmCartridge", Count = 1, Rounds = [] };
            var arms = Enumerable.Range(0, free + 1).Select(i => new ArmState(
                new LoadKey("spare", 0, 0, host, $"storage/{i}"), true, round with { Spent = i == free })).ToArray();
            var drydock = server.System<DrydockSystem>();
            Assert.That(drydock.TryApplyArmaments(map.Grid.Owner, arms, out var error), Is.True, error);

            var contents = storage.Contents.ContainedEntities;
            Assert.That(contents, Is.SupersetOf(stock));
            Assert.That(contents.Count, Is.EqualTo(storage.Capacity));
            Assert.That(contents.Count(uid => entities.HasComponent<CartridgeAmmoComponent>(uid)), Is.EqualTo(free));
            var (overflow, transform) = entities.EntityQuery<CartridgeAmmoComponent, TransformComponent>()
                .Single(e => e.Item2.ParentUid == map.Grid.Owner);
            Assert.That(transform.Coordinates, Is.EqualTo(coords));
            Assert.That(overflow.Spent, Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
