using System.IO;
using System.Linq;
using Content.Server._Mono.SafetyDepositBox;
using Content.Server._WF.SafetyDepositBox;
using Content.Server.Traitor.Uplink;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Contraband;
using Content.Shared.PDA;
using Content.Shared.Stacks;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Store.Components;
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
            var deposits = server.System<SafetyDepositBoxSystem>();
            EntityUid Spawn(string prototype) => entities.SpawnAttachedTo(prototype, map.GridCoords);
            var box = Spawn("SafetyDepositBoxLarge");
            var filter = entities.GetComponent<SafetyDepositFilterComponent>(box);
            bool Accepts(EntityUid uid) => storage.CanInsert(box, uid, out _, ignoreStacks: true);

            foreach (var prototype in new[] { "Pen", "Paper", "PillDexalin", "PlushieBee", "Beaker", "WeaponPistolMk58", "Implanter" })
                Assert.That(Accepts(Spawn(prototype)), Is.True, prototype);

            foreach (var prototype in new[]
                     {
                         "PassengerIDCard", "ShipVoucherPolaris", "FederationMilitaryCredit1", "Doubloon1",
                         "EncryptionKeyCommon", "BaseSecurityUplinkRadio", "TSFHandheldOverwatchConsole",
                         "ClothingEyesTSFOfficerGlasses", "WeaponEnergyGunFrost", "WeaponRevolverDragoon", "WeaponPistolDamocles",
                         "WeaponEnergyShotgunOverseer", "WeaponShotgunBulldog", "WeaponSubMachineGunAtreides", "SheetPdvComposite1", "MonolithicCrystalSmall",
                         "UndeterminedPDVTarkhanKit", "RadioImplanter", "UplinkImplanter", "ResearchAndDevelopmentServerMachineCircuitboard",
                         "ResearchAndDevelopmentServerFlatpack", "ClothingBackpackHolding", "SafetyDepositBoxSmall", "PillRomerol",
                     })
                Assert.That(Accepts(Spawn(prototype)), Is.False, prototype);

            EntityUid RoundTrip(EntityUid item, string prototype)
            {
                using var output = new StringWriter();
                Assert.That(deposits.TrySaveDepositItem(filter, item, output, out _), Is.True, prototype);
                using var input = new StringReader(output.ToString());
                Assert.That(loader.TryLoadEntity(input, prototype, out var loaded), Is.True, prototype);
                Assert.That(Accepts(loaded!.Value.Owner), Is.True, prototype);
                return loaded.Value.Owner;
            }

            foreach (var (prototype, slotId) in new[]
                     {
                         ("PassengerPDA", "PDA-id"),
                         ("ClothingHeadsetGrey", "key_slots"),
                         ("Implanter", "implanter_slot"),
                         ("AccessConfigurator", "AccessOverrider-privilegedId"),
                     })
            {
                var device = Spawn(prototype);
                var contents = containers.GetContainer(device, slotId);
                if (prototype == "Implanter")
                    Assert.That(containers.Insert(Spawn("StorageImplant"), contents, force: true));
                if (prototype == "AccessConfigurator")
                    Assert.That(containers.Insert(Spawn("PassengerIDCard"), contents));
                Assert.That(contents.Count, Is.Positive, prototype);
                Assert.That(Accepts(device), Is.False, prototype);
                foreach (var child in contents.ContainedEntities.ToArray())
                    entities.DeleteEntity(child);
                Assert.That(Accepts(device), Is.True, prototype);
                if (entities.TryGetComponent<PdaComponent>(device, out var pda))
                    pda.PdaOwner = box;
                var empty = RoundTrip(device, prototype);
                Assert.That(containers.GetContainer(empty, slotId).Count, Is.Zero, prototype);
                if (prototype == "PassengerPDA")
                {
                    Assert.That(pda!.PdaOwner, Is.EqualTo(box));
                    Assert.That(entities.GetComponent<PdaComponent>(empty).PdaOwner, Is.Null);
                    entities.EnsureComponent<UplinkComponent>(device);
                    Assert.That(Accepts(device), Is.False);
                    entities.GetComponent<StoreComponent>(empty).Balance["Telecrystal"] = 1;
                    Assert.That(Accepts(empty), Is.False);
                }
            }

            foreach (var implant in new[] { "RadioImplant", "UplinkImplant" })
            {
                var tool = Spawn("Implanter");
                var implantSlot = containers.GetContainer(tool, "implanter_slot");
                Assert.That(containers.Insert(Spawn(implant), implantSlot, force: true));
                Assert.That(Accepts(tool), Is.False, implant);
            }

            var light = Spawn("LightImplanter");
            Assert.That(Accepts(light), Is.True);
            var loadedLight = RoundTrip(light, "LightImplanter");
            Assert.That(containers.GetContainer(loadedLight, "implanter_slot").Count, Is.EqualTo(1));
            entities.DeleteEntity(containers.GetContainer(light, "implanter_slot").ContainedEntities.Single());
            var spent = RoundTrip(light, "LightImplanter");
            Assert.That(containers.GetContainer(spent, "implanter_slot").Count, Is.Zero);

            var drozd = Spawn("WeaponSubMachineGunDrozd");
            Assert.That(Accepts(drozd), Is.True);
            var gun = RoundTrip(drozd, "WeaponSubMachineGunDrozd");
            Assert.That(containers.GetContainer(gun, "gun_magazine").Count, Is.EqualTo(1));

            var plush = Spawn("PlushieBee");
            var stash = containers.GetContainer(plush, "stash");
            var vial = Spawn("Beaker");
            var liquid = solutions.EnumerateSolutions(vial).First().Solution;
            Assert.That(solutions.TryAddReagent(liquid, "Water", 1));
            Assert.That(containers.Insert(vial, stash, force: true));
            Assert.That(Accepts(plush), Is.True);
            var restored = RoundTrip(plush, "PlushieBee");
            Assert.That(containers.GetContainer(restored, "stash").Count, Is.EqualTo(1));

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
