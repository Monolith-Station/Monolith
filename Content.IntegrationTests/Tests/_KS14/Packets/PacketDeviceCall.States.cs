using System.Linq;
using Content.Server.Materials;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Storage.Components; // Mono
using Content.Server.VendingMachines;
using Content.Shared.Atmos;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.NodeContainer;
using Content.Shared.Storage; // Mono
using Content.Shared.VendingMachines;
using Robust.Shared.Containers; // Mono
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._KS14.Packets;

public sealed partial class PacketDeviceCallTest
{
    [TestCase("GasPressurePump", "GasPressurePumpState", "state.Pressure === 73.5 && state.Enabled", TestName = "GasPressurePumpStateReadsTarget")]
    [TestCase("GasVolumePump", "GasVolumePumpState", "state.Volume === 73.5 && state.Enabled", TestName = "GasVolumePumpStateReadsTarget")]
    public Task PumpStateReadsTarget(string prototype, string stateType, string expected) =>
        CheckReadback(prototype, stateType, expected, before: """
            const control = new GasPumpCall();
            control.TransferRate = 73.5;
            control.Enabled = true;
            call(TARGET_FREQ, TARGET_ADD, control);
            """);

    [Test]
    public Task GasNodeStateReadsPipeContents() =>
        CheckReadback("GasPipeStraight", "GasNodeState",
            "state.TotalMoles === 12 && state.Temperature === 300 && state.Pressure > 0 && state.Gas[0] === 'Oxygen' && state.Moles[0] === 12",
            (test, target) =>
            {
                var nodes = test.Pair.Server.EntMan.GetComponent<NodeContainerComponent>(target);
                var pipe = (PipeNode) nodes.Nodes["pipe"];
                pipe.Air.Temperature = 300;
                pipe.Air.SetMoles(Gas.Oxygen, 12);
                return target;
            });

    [Test]
    public Task AmeStateReadsInjectionAndStability() =>
        CheckReadback("AmeController", "AmeState",
            "state.InjectionAmount === 7 && !state.Injecting && state.Stability === 100", before: """
            const control = new AmeControlCall();
            control.Injection = 7;
            call(TARGET_FREQ, TARGET_ADD, control);
            """);

    [Test]
    public Task NuclearReactorStateReadsRodInsertion() =>
        CheckReadback("NuclearReactorEmpty", "NuclearReactorState", "state.RodInsertion === 0.375", before: """
            const control = new NuclearReactorControlCall();
            control.RodInsertion = 0.375;
            call(TARGET_FREQ, TARGET_ADD, control);
            """);

    [Test]
    public Task TurbineStateReadsLoadAndFlow() =>
        CheckReadback("TurbineSmall", "TurbineState", "state.StatorLoad > 0 && state.FlowRate > 0");

    [Test]
    public Task HydroTrayStateReadsWaterAndNutrients() =>
        CheckReadback("hydroponicsTray", "HydroTrayState",
            "state.SeedName === 'none' && state.WaterLevel > 0 && state.NutritionLevel > 0 && !state.Dead");

    // Mono Start
    [Test]
    public Task EntityStorageStateCountsDuplicateItems() =>
        CheckReadback("CrateGenericSteel", "EntityStorageState",
            "!state.Open && state.Capacity > 0 && state.Items.length === 1 && state.Items[0] === 'Screwdriver' && state.Amount[0] === 2",
            (test, target) =>
            {
                var server = test.Pair.Server;
                var contents = server.EntMan.GetComponent<EntityStorageComponent>(target).Contents;
                var containers = server.System<SharedContainerSystem>();
                Assert.That(containers.Insert(test.Spawn("Screwdriver"), contents), Is.True);
                Assert.That(containers.Insert(test.Spawn("Screwdriver"), contents), Is.True);
                return target;
            });

    [Test]
    public Task EntityStorageStateCountsStackUnits() =>
        CheckReadback("OreBox", "EntityStorageState",
            "!state.Open && state.Capacity === 60 && state.Items[0] === 'SteelOre' && state.Amount[0] > 1",
            (test, target) =>
            {
                var server = test.Pair.Server;
                var contents = server.EntMan.GetComponent<StorageComponent>(target).Container;
                Assert.That(server.System<SharedContainerSystem>().Insert(test.Spawn("SteelOre"), contents), Is.True);
                return target;
            });
    // Mono End

    [Test]
    public Task MaterialStorageStateReadsLatheContents() =>
        CheckReadback("Autolathe", "MaterialStorageState", "state.Materials[0].Id === 'Steel' && state.Amount[0] === 1250",
            (test, target) =>
            {
                Assert.That(test.Pair.Server.System<MaterialStorageSystem>().TrySetMaterialAmount(target, "Steel", 1250), Is.True);
                return target;
            });

    [Test]
    public Task ChemMasterStateReadsBufferContents() =>
        CheckReadback("ChemMaster", "ChemMasterState", "state.BufferReagents[0].Id === 'Water' && state.BufferQuantity[0] === 12",
            (test, target) =>
            {
                var solutions = test.Pair.Server.System<SharedSolutionContainerSystem>();
                Assert.That(solutions.TryGetSolution(target, SharedChemMaster.BufferSolutionName, out var buffer), Is.True);
                Assert.That(solutions.TryAddReagent(buffer.Value, "Water", 12), Is.True);
                return target;
            });

    [Test, Explicit("Known regression: SolutionState writes to unallocated result arrays.")]
    public Task SolutionStateReadsFilledBeaker() =>
        CheckReadback("Beaker", "SolutionState", "state.Reagents[0].Id === 'Water' && state.Quantity[0] === 12",
            (test, beaker) =>
            {
                var solutions = test.Pair.Server.System<SharedSolutionContainerSystem>();
                Assert.That(solutions.TryGetFitsInDispenser(beaker, out var solution, out _), Is.True);
                Assert.That(solutions.TryAddReagent(solution.Value, "Water", 12), Is.True);
                return solution.Value.Owner;
            });

    [Test]
    public Task VendingMachineStateReadsStock() =>
        CheckReadback("VendingMachineCola", "VendingMachineState", "state.Items[0] === 'DrinkColaCan' && state.Amount[0] === 4",
            (test, target) =>
            {
                var vending = test.Pair.Server.EntMan.GetComponent<VendingMachineComponent>(target);
                // Restocking adds to the randomized starting stock rather than replacing it.
                vending.Inventory.Clear();
                test.Pair.Server.System<VendingMachineSystem>().RestockInventoryFromPrototype(target, vending);
                var first = vending.Inventory.Values.First();
                Assert.That(first.ID, Is.EqualTo("DrinkColaCan"));
                Assert.That(first.Amount, Is.EqualTo(4));
                return target;
            });

    private async Task CheckReadback(string prototype, string stateType, string expected,
        Func<PacketTest, EntityUid, EntityUid> setUpTarget = null, string before = "")
    {
        await using var test = await StartPacketTest();
        EntityUid target = default;
        await test.Pair.Server.WaitPost(() => target = test.Spawn(prototype));
        await test.Pair.Server.WaitRunTicks(1); // Initialize node groups and other tick-driven components.
        await test.Pair.Server.WaitAssertion(() =>
        {
            if (setUpTarget != null)
                target = setUpTarget(test, target);

            test.Run(target, $$"""
                {{before}}
                const state = new {{stateType}}();
                call(TARGET_FREQ, TARGET_ADD, state);
                if (!({{expected}}))
                    throw new Error('{{stateType}} did not report the prepared state: {{expected.Replace("'", "\\'")}}');
                log('packet-{{stateType}}-verified');
                """);
        });

        await test.WaitForLog($"packet-{stateType}-verified");
    }
}
