using System.Linq;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.ShipRepair;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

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

    private static void AssertLinked(IEntityManager entities, EntityUid mount, EntityUid gun)
    {
        Assert.That(entities.GetComponent<TransformComponent>(mount).Anchored, Is.True);
        Assert.That(entities.GetComponent<TransformComponent>(gun).Anchored, Is.True);
        Assert.That(entities.GetComponent<HardpointComponent>(mount).anchoring, Is.EqualTo(gun));
        Assert.That(entities.GetComponent<HardpointAnchorableOnlyComponent>(gun).anchoredTo, Is.EqualTo(mount));
    }
}
