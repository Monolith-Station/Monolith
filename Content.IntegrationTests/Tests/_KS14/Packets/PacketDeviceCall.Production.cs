using System.Linq;
using Content.Server.DeviceLinking.Systems;
using Content.Server.Materials;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Systems;
using Content.Server.Xenoarchaeology.Artifact;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DeviceLinking;
using Content.Shared.Placeable;
using Content.Shared.Research.Components;
using Content.Shared.Stacks;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._KS14.Packets;

public sealed partial class PacketDeviceCallTest
{
    [Test]
    public async Task LatheExtractCallEjectsWholeSheetsAndKeepsRemainder()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var materials = server.System<MaterialStorageSystem>();
        EntityUid lathe = default;
        await server.WaitAssertion(() =>
        {
            lathe = test.Spawn("Autolathe");
            Assert.That(materials.TryChangeMaterialAmount(lathe, "Steel", 500), Is.True);

            test.Run(lathe, """
                const extract = new LatheExtractCall();
                extract.Materials = ["Steel"];
                extract.Amount = [250];
                call(TARGET_FREQ, TARGET_ADD, extract);
                log("packet-lathe-extract-complete");
                """);
        });

        await test.WaitForLog("packet-lathe-extract-complete");
        await server.WaitAssertion(() =>
        {
            var sheets = server.System<EntityLookupSystem>().GetEntitiesInRange(test.Coords, 2f, LookupFlags.All | LookupFlags.Approximate)
                .Where(uid => entities.TryGetComponent<StackComponent>(uid, out var stack) && stack.StackTypeId.Id == "Steel")
                .Sum(uid => entities.GetComponent<StackComponent>(uid).Count);
            Assert.That(sheets, Is.EqualTo(2));
            Assert.That(materials.GetMaterialAmount(lathe, "Steel"), Is.EqualTo(300));
        });
    }

    [Test]
    public async Task LathePrintCallProducesRequestedTools()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var materials = server.System<MaterialStorageSystem>();
        await server.WaitAssertion(() =>
        {
            var lathe = test.Spawn("Autolathe");
            PowerPacketDevice(entities, server.System<PowerReceiverSystem>(), lathe);
            Assert.That(materials.TryChangeMaterialAmount(lathe, "Steel", 1000), Is.True);
            Assert.That(materials.TryChangeMaterialAmount(lathe, "Plastic", 1000), Is.True);

            test.Run(lathe, """
                const print = new LathePrintCall();
                print.Recipes = ["Screwdriver"];
                print.Amount = [2];
                call(TARGET_FREQ, TARGET_ADD, print);
                log("packet-lathe-print-submitted");
                """);
        });

        await test.WaitForLog("packet-lathe-print-submitted");
        await test.Pair.RunSeconds(6);
        await server.WaitAssertion(() =>
        {
            var tools = server.System<EntityLookupSystem>().GetEntitiesInRange(test.Coords, 2f, LookupFlags.All | LookupFlags.Approximate)
                .Count(uid => entities.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "Screwdriver");
            Assert.That(tools, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ChemMasterTransferCallMovesOnlyRequestedReagent()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var solutions = server.System<SharedSolutionContainerSystem>();
        EntityUid chemMaster = default;
        EntityUid beaker = default;
        await server.WaitAssertion(() =>
        {
            chemMaster = test.Spawn("ChemMaster");
            beaker = test.Spawn("Beaker");
            Assert.That(server.System<ItemSlotsSystem>().TryInsert(chemMaster, SharedChemMaster.InputSlotName, beaker, null), Is.True);
            Assert.That(solutions.TryGetSolution(chemMaster, SharedChemMaster.BufferSolutionName, out var buffer, out _), Is.True);
            Assert.That(solutions.TryAddReagent(buffer!.Value, "Water", 12), Is.True);
            Assert.That(solutions.TryAddReagent(buffer.Value, "Sugar", 3), Is.True);

            test.Run(chemMaster, """
                const transfer = new ChemMasterTransferCall();
                transfer.Mode = "Transfer";
                transfer.FromBuffer = true;
                transfer.Reagents = ["Water"];
                transfer.Amount = [4.5];
                call(TARGET_FREQ, TARGET_ADD, transfer);
                log("packet-chem-master-transfer-complete");
                """);
        });

        await test.WaitForLog("packet-chem-master-transfer-complete");
        await server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(chemMaster, SharedChemMaster.BufferSolutionName, out _, out var buffer), Is.True);
            Assert.That(solutions.TryGetFitsInDispenser(beaker, out _, out var contents), Is.True);
            Assert.That(buffer!.GetTotalPrototypeQuantity("Water").Float(), Is.EqualTo(7.5f));
            Assert.That(buffer.GetTotalPrototypeQuantity("Sugar").Float(), Is.EqualTo(3f));
            Assert.That(contents!.GetTotalPrototypeQuantity("Water").Float(), Is.EqualTo(4.5f));
            Assert.That(contents.GetTotalPrototypeQuantity("Sugar").Float(), Is.Zero);
        });
    }

    [Test]
    public async Task ArtifactExtractCallCreditsResearchAndConsumesNodeReward()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        ResearchServerComponent researchServer = null!;
        XenoArtifactNodeComponent unlockedNode = null!;
        int initialPoints = 0;
        int expectedReward = 0;
        await server.WaitAssertion(() =>
        {
            var console = test.Spawn("ComputerAnalysisConsole");
            var analyzer = test.Spawn("MachineArtifactAnalyzer");
            var artifact = test.Spawn("SimpleXenoArtifact");
            var research = test.Spawn("ResearchAndDevelopmentServer");
            var power = server.System<PowerReceiverSystem>();
            PowerPacketDevice(entities, power, console);
            PowerPacketDevice(entities, power, analyzer);

            var source = entities.GetComponent<DeviceLinkSourceComponent>(console);
            var sink = entities.GetComponent<DeviceLinkSinkComponent>(analyzer);
            Assert.That(server.System<DeviceLinkSystem>().TryAddLink(null, (console, source), (analyzer, sink),
                "ArtifactAnalyzerSender", "ArtifactAnalyzerReceiver"), Is.True);
            // Simulate the placement notification without relying on fixture overlap or physics timing.
            var placed = new ItemPlacedEvent(artifact);
            entities.EventBus.RaiseLocalEvent(analyzer, ref placed);

            server.System<ResearchSystem>().RegisterClient(console, research);
            researchServer = entities.GetComponent<ResearchServerComponent>(research);
            initialPoints = researchServer.Points;

            var artifactComponent = entities.GetComponent<XenoArtifactComponent>(artifact);
            var artifactSystem = server.System<XenoArtifactSystem>();
            var node = artifactSystem.GetAllNodes((artifact, artifactComponent)).First();
            artifactSystem.SetNodeUnlocked((artifact, artifactComponent), node);
            unlockedNode = node.Comp;
            expectedReward = (int) MathF.Round(unlockedNode.PointValue * artifactComponent.ResearchMultiplier);
            Assert.That(expectedReward, Is.Positive);
            Assert.That(unlockedNode.ConsumedResearchValue, Is.Zero);

            test.Run(console, """
                call(TARGET_FREQ, TARGET_ADD, new ArtifactExtractCall());
                log("packet-artifact-extract-complete");
                """);
        });

        await test.WaitForLog("packet-artifact-extract-complete");
        await server.WaitAssertion(() =>
        {
            Assert.That(researchServer.Points, Is.EqualTo(initialPoints + expectedReward));
            Assert.That(unlockedNode.ConsumedResearchValue, Is.EqualTo(expectedReward));
        });
    }

    private static void PowerPacketDevice(IEntityManager entities, PowerReceiverSystem power, EntityUid device)
    {
        // Bypass the external power network on the test grid, leaving the machine's normal operation enabled.
        power.SetNeedsPower(device, false);
        entities.GetComponent<ApcPowerReceiverComponent>(device).Powered = true;
    }
}
