using System.Linq;
using System.Numerics;
using Content.Server._Crescent.ShipShields;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.Sector.Control;
using Content.Server._Mono.ShipRepair;
using Content.Server._NF.Shipyard.Components;
using Content.Server.Station.Systems;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared.Charges.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Station;
using Moq;
using Robust.Shared.Console;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class HardpointRepairTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task LiveSpawnsAndRepairsRestoreFireControl(bool gunFirst)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var repair = server.System<ShipRepairSystem>();
        var grid = map.Grid.Owner;
        var gun = EntityUid.Invalid;
        var mount = EntityUid.Invalid;
        FireControlServerComponent control = default!;
        await server.WaitAssertion(() =>
        {
            var controller = entities.SpawnAttachedTo(null, map.GridCoords);
            control = entities.AddComponent<FireControlServerComponent>(controller);
            control.ConnectedGrid = grid;
            control.ProcessingPower = 10000;
            entities.AddComponent<FireControlGridComponent>(grid).ControllingServer = controller;

            if (gunFirst)
                gun = entities.SpawnAttachedTo("WeaponTurretVespera", map.GridCoords);

            var wrongMount = entities.SpawnAttachedTo("HardpointBallisticMedium", map.GridCoords);
            Assert.That(entities.GetComponent<HardpointComponent>(wrongMount).anchoring, Is.Null);
            entities.DeleteEntity(wrongMount);

            mount = entities.SpawnAttachedTo("HardpointMissileMedium", map.GridCoords);
            if (!gunFirst)
                gun = entities.SpawnAttachedTo("WeaponTurretVespera", new EntityCoordinates(mount, 0f, 0f));

            AssertLinked(entities, mount, gun);
            repair.GenerateRepairData(grid);
        });

        await pair.RunSeconds(0.5f);
        await server.WaitAssertion(() =>
        {
            Assert.That(control.Controlled, Does.Contain(gun));
            entities.DeleteEntity(mount);
            Assert.That(entities.GetComponent<TransformComponent>(gun).Anchored, Is.True);
            Assert.That(entities.GetComponent<HardpointAnchorableOnlyComponent>(gun).anchoredTo, Is.Null);
        });

        await pair.RunSeconds(0.5f);
        await server.WaitAssertion(() =>
        {
            Assert.That(control.Controlled, Does.Not.Contain(gun));
            Assert.That(entities.GetComponent<FireControllableComponent>(gun).ControllingServer, Is.Null);

            var data = entities.GetComponent<ShipRepairDataComponent>(grid);
            var specs = data.Chunks.Values.SelectMany(chunk => chunk.Entities.Values).ToArray();
            var mountSpec = specs.Single(spec => data.EntityPalette[spec.ProtoIndex].Id == "HardpointMissileMedium");
            var gunSpec = specs.Single(spec => data.EntityPalette[spec.ProtoIndex].Id == "WeaponTurretVespera");
            mount = repair.ReinstateEntity((grid, data), mountSpec) ?? EntityUid.Invalid;
            Assert.That(mount.IsValid(), Is.True);
            AssertLinked(entities, mount, gun);

            entities.DeleteEntity(gun);
            gun = repair.ReinstateEntity((grid, data), gunSpec) ?? EntityUid.Invalid;
            Assert.That(gun.IsValid(), Is.True);
            AssertLinked(entities, mount, gun);
        });

        await pair.RunSeconds(0.5f);
        await server.WaitAssertion(() => Assert.That(control.Controlled, Does.Contain(gun)));
        await pair.CleanReturnAsync();
    }

    [TestCase("Shiv")]
    [TestCase("Venom")]
    public async Task PurchaseSnapshotsMountsWithoutGuns(string name)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var station = new StationConfig { StationPrototype = "StandardFrontierStation" };
            server.System<StationSystem>().InitializeNewStation(station, [map.Grid.Owner]);
            server.System<SharedMapSystem>().SetTile(map.Grid, Vector2i.Left, map.Tile.Tile);
            var console = entities.SpawnAttachedTo("ComputerShipyard", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var buyer = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(map.Grid, -0.5f, 0.5f));
            entities.EnsureComponent<BankAccountComponent>(buyer);
            entities.EnsureComponent<ShipyardListingComponent>(console).Shuttles.Add(name);
            Assert.That(entities.TrySpawnInContainer("ShipVoucherFrontierIronMan", console, "ShipyardConsole-targetId", out var voucher), Is.True);
            entities.GetComponent<ShipyardVoucherComponent>(voucher!.Value).Vessels.Add(name);
            const ShipyardConsoleUiKey key = ShipyardConsoleUiKey.Shipyard;
            server.System<SharedUserInterfaceSystem>().OpenUi(console, key, buyer);
            entities.EventBus.RaiseLocalEvent(console, new ShipyardConsolePurchaseMessage(name) { Actor = buyer, UiKey = key });

            Assert.That(entities.HasComponent<ShuttleDeedComponent>(voucher), Is.True);
            var (_, snapshot) = entities.EntityQuery<VesselComponent, ShipRepairDataComponent>(includePaused: true)
                .Single(pair => pair.Item1.VesselId.Id == name);
            Assert.That(snapshot.EntityPalette.Any(p => p.Id == "HardpointBallisticMedium"), Is.True);
            Assert.That(snapshot.EntityPalette.Any(p => p.Id == "WeaponTurretDravon"), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RepairDeviceRestoresOnlyTheMount(bool gunSurvives)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var grid = map.Grid.Owner;
        var click = new EntityCoordinates(grid, 0.5f, 0.5f);
        var gun = EntityUid.Invalid;
        var tool = EntityUid.Invalid;
        var charges = server.System<SharedChargesSystem>();
        await server.WaitAssertion(() =>
        {
            server.System<SharedMapSystem>().SetTile(map.Grid, Vector2i.Left, map.Tile.Tile);
            entities.AddComponent<VesselComponent>(grid).VesselId = "Shiv";
            var mount = entities.SpawnAttachedTo("HardpointBallisticMedium", click);
            gun = entities.SpawnAttachedTo("WeaponTurretDravon", click);
            AssertLinked(entities, mount, gun);
            server.System<ShipRepairSystem>().GenerateRepairData(grid);
            var data = entities.GetComponent<ShipRepairDataComponent>(grid);
            Assert.That(data.EntityPalette.Any(p => p.Id == "WeaponTurretDravon"), Is.False);
            var cost = entities.GetComponent<ShipRepairableComponent>(mount).RepairCost;
            entities.DeleteEntity(mount);

            var adjacent = new EntityCoordinates(grid, -0.5f, 0.5f);
            var user = entities.SpawnAttachedTo("MobHuman", adjacent);
            tool = entities.SpawnAttachedTo("ShipRepairDeviceEmpty", adjacent);
            charges.AddCharges(tool, cost);
            entities.GetComponent<ShipRepairToolComponent>(tool).RepairTimeMultiplier = 0.001f;
            Assert.That(server.System<SharedHandsSystem>().TryPickup(user, tool), Is.True);

            bool StartRepair()
            {
                var interact = new AfterInteractEvent(user, tool, null, click, true);
                entities.EventBus.RaiseLocalEvent(tool, interact);
                return interact.Handled;
            }

            if (!gunSurvives)
            {
                entities.DeleteEntity(gun);
                var incompatible = entities.SpawnAttachedTo("WeaponTurretVespera", click);
                Assert.That(StartRepair(), Is.False);
                entities.DeleteEntity(incompatible);
            }
            Assert.That(StartRepair(), Is.True);
        });
        await pair.RunSeconds(0.5f);
        await server.WaitAssertion(() =>
        {
            var occupants = server.System<SharedMapSystem>().GetAnchoredEntities(map.Grid, Vector2i.Zero).ToArray();
            var mount = occupants.Single(uid => entities.HasComponent<HardpointComponent>(uid));
            Assert.That(occupants.Count(uid => entities.HasComponent<HardpointAnchorableOnlyComponent>(uid)),
                Is.EqualTo(gunSurvives ? 1 : 0));
            if (gunSurvives)
                AssertLinked(entities, mount, gun);
            Assert.That(charges.IsEmpty(tool), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShieldDoesntBlockMountConstruction()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var grid = map.Grid;
            var control = server.System<StrategicControlSystem>();
            server.System<ShipShieldsSystem>().ShieldEntityCmd(Mock.Of<IConsoleShell>(), "", [grid.Owner.ToString()]);
            var shield = entities.GetComponent<ShipShieldedComponent>(grid).Shield;
            var center = server.System<SharedMapSystem>().GridTileToWorld(grid, grid.Comp, Vector2i.Zero);
            var hits = server.System<EntityLookupSystem>().GetEntitiesIntersecting(center.MapId,
                Box2.CenteredAround(center.Position, Vector2.One * 0.9f), LookupFlags.Static | LookupFlags.Dynamic);
            Assert.That(hits, Does.Contain(shield));
            Assert.That(control.MountObstructed(grid, Vector2i.Zero), Is.False);
            var crate = entities.SpawnAttachedTo("CrateGeneric", new EntityCoordinates(grid, 0.5f, 0.5f));
            Assert.That(control.MountObstructed(grid, Vector2i.Zero), Is.True);
            entities.DeleteEntity(crate);
            Assert.That(control.MountObstructed(grid, Vector2i.Zero), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    private static void AssertLinked(IEntityManager entities, EntityUid mount, EntityUid gun)
    {
        Assert.That(entities.GetComponent<TransformComponent>(mount).Anchored, Is.True);
        Assert.That(entities.GetComponent<TransformComponent>(gun).Anchored, Is.True);
        Assert.That(entities.GetComponent<HardpointComponent>(mount).anchoring, Is.EqualTo(gun));
        Assert.That(entities.GetComponent<HardpointAnchorableOnlyComponent>(gun).anchoredTo, Is.EqualTo(mount));
    }
}
