using Content.Server.Ame.Components;
using Content.Server.Atmos.Piping.Binary.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared.Ame.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Containers.ItemSlots;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._KS14.Packets;

public sealed partial class PacketDeviceCallTest
{
    [TestCase("GasPressurePump")]
    [TestCase("GasVolumePump")]
    public async Task GasPumpCallEnablesPumpAndSetsTarget(string prototype)
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        EntityUid target = default;
        await server.WaitPost(() =>
        {
            target = test.Spawn(prototype);
            test.Run(target, """
                const pump = new GasPumpCall();
                pump.TransferRate = 73.5;
                pump.Enabled = true;
                call(TARGET_FREQ, TARGET_ADD, pump);
                log("packet-gas-pump-applied");
                """);
        });

        await test.WaitForLog("packet-gas-pump-applied");
        await server.WaitAssertion(() =>
        {
            if (prototype == "GasPressurePump")
            {
                var pump = entities.GetComponent<GasPressurePumpComponent>(target);
                Assert.That(pump.TargetPressure, Is.EqualTo(73.5f));
                Assert.That(pump.Enabled, Is.True);
            }
            else
            {
                var pump = entities.GetComponent<GasVolumePumpComponent>(target);
                Assert.That(pump.TransferRate, Is.EqualTo(73.5f));
                Assert.That(pump.Enabled, Is.True);
            }
        });
    }

    [Test]
    public async Task AmeControlCallSetsInjectionAndLocksFuelSlot()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        EntityUid target = default;
        await server.WaitPost(() =>
        {
            target = test.Spawn("AmeController");
            var fuel = test.Spawn("AmeJar");
            Assert.That(server.System<ItemSlotsSystem>().TryInsert(target, SharedAmeControllerComponent.FuelSlotId, fuel, null), Is.True);
            test.Run(target, """
                const amount = new AmeControlCall();
                amount.Injection = 7;
                call(TARGET_FREQ, TARGET_ADD, amount);
                const start = new AmeControlCall();
                start.Injecting = true;
                call(TARGET_FREQ, TARGET_ADD, start);
                log("packet-ame-injection-configured");
                """);
        });

        await test.WaitForLog("packet-ame-injection-configured");
        await server.WaitAssertion(() =>
        {
            var controller = entities.GetComponent<AmeControllerComponent>(target);
            Assert.That(controller.InjectionAmount, Is.EqualTo(7), "Starting injection must preserve the amount.");
            Assert.That(controller.Injecting, Is.True);
            Assert.That(controller.FuelSlot.Locked, Is.True);
        });
    }

    [Test]
    public async Task NuclearReactorControlCallClampsRodInsertion()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        EntityUid target = default;
        await server.WaitPost(() =>
        {
            target = test.Spawn("NuclearReactorEmpty");
            test.Run(target, """
                const control = new NuclearReactorControlCall();
                control.RodInsertion = -0.5;
                call(TARGET_FREQ, TARGET_ADD, control);
                log("packet-reactor-rods-clamped");
                """);
        });

        await test.WaitForLog("packet-reactor-rods-clamped");
        await server.WaitAssertion(() =>
            Assert.That(entities.GetComponent<NuclearReactorComponent>(target).ControlRodInsertion, Is.Zero));
    }
}
