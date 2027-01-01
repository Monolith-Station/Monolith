using System.IO;
using System.Linq;
using Content.Server._Mono.SafetyDepositBox;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Contraband;
using Content.Shared.Stacks;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SafetyDepositFilterTest
{
    [Test]
    public async Task ContentsAndChemistry()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var storage = server.System<SharedStorageSystem>();
            var containers = server.System<SharedContainerSystem>();
            var solutions = server.System<SharedSolutionContainerSystem>();
            var loader = server.System<MapLoaderSystem>();
            EntityUid Spawn(string prototype) => entities.SpawnAttachedTo(prototype, map.GridCoords);
            var box = Spawn("SafetyDepositBoxLarge");
            var filter = entities.GetComponent<SafetyDepositFilterComponent>(box);
            bool Accepts(EntityUid uid) => storage.CanInsert(box, uid, out _, ignoreStacks: true);

            foreach (var prototype in new[] { "Pen", "Paper", "PillDexalin", "PlushieBee", "Beaker", "WeaponPistolMk58" })
                Assert.That(Accepts(Spawn(prototype)), Is.True, prototype);

            foreach (var prototype in new[]
                     {
                         "PassengerIDCard", "PassengerPDA", "ShipVoucherPolaris", "FederationMilitaryCredit1", "Doubloon1",
                         "EncryptionKeyCommon", "ClothingHeadsetGrey", "BaseSecurityUplinkRadio", "TSFHandheldOverwatchConsole",
                         "ClothingEyesTSFOfficerGlasses", "WeaponEnergyGunFrost", "WeaponRevolverDragoon", "WeaponPistolDamocles",
                         "WeaponEnergyShotgunOverseer", "WeaponShotgunBulldog", "WeaponSubMachineGunAtreides", "SheetPdvComposite1", "MonolithicCrystalSmall",
                         "UndeterminedPDVTarkhanKit", "Implanter", "ResearchAndDevelopmentServerMachineCircuitboard",
                         "ResearchAndDevelopmentServerFlatpack", "ClothingBackpackHolding", "SafetyDepositBoxSmall", "PillRomerol",
                     })
                Assert.That(Accepts(Spawn(prototype)), Is.False, prototype);

            var drozd = Spawn("WeaponSubMachineGunDrozd");
            Assert.That(Accepts(drozd), Is.True);
            using var gunWriter = new StringWriter();
            Assert.That(loader.TrySaveEntity(drozd, gunWriter));
            using var gunReader = new StringReader(gunWriter.ToString());
            Assert.That(loader.TryLoadEntity(gunReader, "drozd", out var gun));
            Assert.That(Accepts(gun!.Value.Owner), Is.True);
            Assert.That(containers.GetContainer(gun.Value.Owner, "gun_magazine").Count, Is.EqualTo(1));

            var plush = Spawn("PlushieBee");
            var stash = containers.GetContainer(plush, "stash");
            var vial = Spawn("Beaker");
            var liquid = solutions.EnumerateSolutions(vial).First().Solution;
            Assert.That(solutions.TryAddReagent(liquid, "Water", 1));
            Assert.That(containers.Insert(vial, stash, force: true));
            Assert.That(Accepts(plush), Is.True);
            using var writer = new StringWriter();
            Assert.That(loader.TrySaveEntity(plush, writer));
            using var reader = new StringReader(writer.ToString());
            Assert.That(loader.TryLoadEntity(reader, "plushie", out var restored));
            Assert.That(Accepts(restored!.Value.Owner), Is.True);
            Assert.That(containers.GetContainer(restored.Value.Owner, "stash").Count, Is.EqualTo(1));

            foreach (var reagent in new[] { "Letoferol", "NaturalLetoferol", "ProtoLetoferol", "Vestine", "Stimulants", "Ichor", "Romerol" })
            {
                Assert.That(solutions.TryAddReagent(liquid, reagent, 1), Is.True, reagent);
                Assert.That(Accepts(plush), Is.False, reagent);
                solutions.RemoveAllSolution(liquid);
                Assert.That(solutions.TryAddReagent(liquid, "Water", 1));
            }
            filter.Reagents.Remove("Romerol");
            Assert.That(solutions.TryAddReagent(liquid, "Romerol", 1));
            Assert.That(Accepts(plush), Is.False);
            solutions.RemoveAllSolution(liquid);
            Assert.That(Accepts(plush), Is.True);

            var pen = Spawn("Pen");
            var payout = entities.EnsureComponent<ContrabandComponent>(pen);
            payout.TurnInValues["Doubloon"] = 2;
            payout.TurnInValues["FederationMilitaryCredit"] = 2;
            Assert.That(Accepts(pen), Is.True);
            payout.TurnInValues["Doubloon"]++;
            Assert.That(Accepts(pen), Is.False);
            var sleeve = Spawn("Pen");
            var hidden = containers.EnsureContainer<ContainerSlot>(sleeve, "test");
            Assert.That(containers.Insert(pen, hidden, force: true));
            Assert.That(Accepts(sleeve), Is.False);
            payout.TurnInValues["Doubloon"]--;
            Assert.That(Accepts(sleeve), Is.True);
            entities.EnsureComponent<ContrabandComponent>(sleeve).TurnInValues["FederationMilitaryCredit"] = 1;
            Assert.That(Accepts(sleeve), Is.False);

            var wrench = Spawn("Wrench");
            var reward = entities.EnsureComponent<ContrabandComponent>(wrench);
            reward.TurnInValues["FederationMilitaryCredit"] = 5;
            Assert.That(Accepts(wrench), Is.True);
            reward.TurnInValues["FederationMilitaryCredit"] = 6;
            Assert.That(Accepts(wrench), Is.False);

            var stack = Spawn("SheetSteel10");
            entities.EnsureComponent<ContrabandComponent>(stack).TurnInValues["FederationMilitaryCredit"] = 2;
            Assert.That(Accepts(stack), Is.False);

            var first = Spawn("SheetSteel1");
            var second = Spawn("SheetSteel1");
            var third = Spawn("SheetSteel1");
            foreach (var sheet in new[] { first, second, third })
                entities.EnsureComponent<ContrabandComponent>(sheet).TurnInValues["FederationMilitaryCredit"] = 5;
            Assert.That(storage.Insert(box, first, out _, playSound: false));
            Assert.That(storage.Insert(box, second, out var merged, playSound: false));
            Assert.That(merged, Is.EqualTo(first));
            Assert.That(storage.Insert(box, third, out var separate, playSound: false));
            Assert.That(separate, Is.Null);
            Assert.That(entities.GetComponent<StackComponent>(first).Count, Is.EqualTo(2));
            Assert.That(entities.GetComponent<StackComponent>(third).Count, Is.EqualTo(1));

            var torso = Spawn("TorsoBorg");
            Assert.That(Accepts(torso), Is.True);
            var slot = containers.EnsureContainer<ContainerSlot>(torso, "test");
            Assert.That(containers.Insert(Spawn("ClothingBackpackHolding"), slot, force: true));
            Assert.That(Accepts(torso), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
