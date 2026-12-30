using System.Linq;
using Content.Server._KS14.Packet.Components; // Mono
using Content.Server._KS14.Raycast;
using Content.Server.DeviceLinking.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Radio.EntitySystems;
using Content.Shared._DV.TapeRecorder.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DeviceLinking.Events;
using Content.Shared.Fax.Components;
using Content.Shared.Labels.Components;
using Content.Shared.Paper;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._KS14.Packets;

public sealed partial class PacketDeviceCallTest
{
    // Mono Start
    [TestCase("SurveillanceCameraConstructed")]
    [TestCase("SurveillanceCameraSecurity")]
    [TestCase("SurveillanceWirelessCameraAnchoredConstructed")]
    [TestCase("SurveillanceWirelessCameraMovableConstructed")]
    [TestCase("ClothingNeckWearableCameraPDV")]
    public async Task CamerasHavePacketRaycasters(string prototype)
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        await server.WaitAssertion(() =>
        {
            var camera = test.Spawn(prototype);
            var raycaster = server.EntMan.GetComponent<BasicRaycasterComponent>(camera);
            var packet = server.EntMan.GetComponent<PacketNetworkComponent>(camera);
            Assert.That(raycaster.MaxRaycastAmount, Is.EqualTo(5));
            Assert.That(raycaster.MaxRange, Is.EqualTo(50));
            Assert.That(packet.Frequency.Id, Is.EqualTo("TransmissionFrequency"));
        });
    }
    // Mono End

    [TestCase(false, TestName = "RaycastCallReturnsWallHit")]
    [TestCase(true, TestName = "RaycastCallReturnsWallHitAsync")]
    public async Task RaycastCallReturnsWallHit(bool asyncCall)
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var grid = test.Coords.EntityId;
            var gridComponent = entities.GetComponent<MapGridComponent>(grid);
            var origin = maps.TileIndicesFor(grid, gridComponent, test.Coords);
            var obstruction = origin + new Vector2i(0, -2);
            maps.SetTile((grid, gridComponent), obstruction, maps.GetTileRef((grid, gridComponent), origin).Tile);

            var wall = entities.SpawnAttachedTo("WallSolid", maps.GridTileToLocal(grid, gridComponent, obstruction));
            server.System<MetaDataSystem>().SetEntityName(wall, "Packet raycast marker");
            var target = entities.SpawnAttachedTo(null, maps.GridTileToLocal(grid, gridComponent, origin));
            entities.AddComponent<BasicRaycasterComponent>(target);

            test.Run(target, """
                const ray = new RaycastCall();
                ray.Amount = 1;
                ray.Angle = 0;
                ray.Range = 4;
                function checkHit() {
                    const hit = ray.Results[0];
                    if (!hit || hit.Name !== 'Packet raycast marker' || !(hit.Range > 1 && hit.Range < 2))
                        throw new Error('Unexpected raycast result: ' + hit?.Name + ' at ' + hit?.Range);
                    log('packet-raycast-wall-hit');
                }
                """ + (asyncCall
                    ? "\ncall_async(TARGET_FREQ, TARGET_ADD, ray).then(checkHit).catch(error => log(String(error)));"
                    : "\ncall(TARGET_FREQ, TARGET_ADD, ray); checkHit();"));
        });

        await test.WaitForLog("packet-raycast-wall-hit");
    }

    [Test]
    public async Task SignalCallStartsCountdown()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        EntityUid timer = default;
        await server.WaitAssertion(() =>
        {
            timer = test.Spawn("SignalTimer");
            Assert.That(server.EntMan.HasComponent<ActiveSignalTimerComponent>(timer), Is.False);
            test.Run(timer, """
                const signal = new SignalCall();
                signal.PortName = "Trigger";
                call(TARGET_FREQ, TARGET_ADD, signal);
                log("packet-signal-triggered");
                """);
        });

        await test.WaitForLog("packet-signal-triggered");
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.HasComponent<ActiveSignalTimerComponent>(timer), Is.True));
    }

    [Test]
    public async Task SpeakerCallIsHeardByTapeRecorder()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        TapeCassetteComponent cassette = null!;
        await server.WaitAssertion(() =>
        {
            cassette = PreparePacketTape(test);
            var speaker = test.Spawn("TapeRecorder"); // Has Speech, but this recorder is not recording.
            server.System<MetaDataSystem>().SetEntityName(speaker, "Packet test speaker");
            test.Run(speaker, """
                const speaker = new SpeakerCall();
                speaker.Text = "Packet speaker check.";
                call(TARGET_FREQ, TARGET_ADD, speaker);
                log("packet-speaker-spoke");
                """);
        });

        await test.WaitForLog("packet-speaker-spoke");
        await server.WaitRunTicks(1); // Flush the tape recorder's buffer.
        await server.WaitAssertion(() =>
            Assert.That(cassette.RecordedData.Select(entry => (entry.Name, entry.Message)),
                Is.EqualTo(new[] { ("Packet test speaker", "Packet speaker check.") })));
    }

    [Test]
    public async Task FaxPrintCallPrintsLabeledPaper()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        FaxMachineComponent fax = null!;
        await server.WaitAssertion(() =>
        {
            var target = test.Spawn("FaxMachineBase");
            fax = server.EntMan.GetComponent<FaxMachineComponent>(target);
            PowerPacketDevice(server.EntMan, server.System<PowerReceiverSystem>(), target);
            Assert.That(fax.PrintingQueue, Is.Empty);
            test.Run(target, """
                const fax = new FaxPrintCall();
                fax.Label = "Packet delivery";
                fax.Text = "The cargo is accounted for.";
                call(TARGET_FREQ, TARGET_ADD, fax);
                log("packet-fax-print-queued");
                """);
        });

        await test.WaitForLog("packet-fax-print-queued");
        await test.Pair.RunSeconds(fax.PrintingTime + 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(fax.PrintingQueue, Is.Empty);
            var paper = server.System<EntityLookupSystem>().GetEntitiesInRange(test.Coords, 2f, LookupFlags.All | LookupFlags.Approximate)
                .Single(uid => server.EntMan.HasComponent<PaperComponent>(uid));
            Assert.That(server.EntMan.GetComponent<LabelComponent>(paper).CurrentLabel, Is.EqualTo("Packet delivery"));
            Assert.That(server.EntMan.GetComponent<PaperComponent>(paper).Content, Is.EqualTo("The cargo is accounted for."));
        });
    }

    [Test]
    public async Task RadioMessageCallIsRelayedByReceivingRadio()
    {
        await using var test = await StartPacketTest();
        var server = test.Pair.Server;
        EntityUid transmitter = default;
        EntityUid receiver = default;
        TapeCassetteComponent cassette = null!;
        await server.WaitAssertion(() =>
        {
            cassette = PreparePacketTape(test);
            transmitter = test.Spawn("RadioHandheld");
            receiver = test.Spawn("RadioHandheld");
        });

        // The radios start with their speakers off, which queues removal of ActiveRadioComponent.
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            server.System<RadioDeviceSystem>().SetSpeakerEnabled(receiver, null, true, quiet: true);
            test.Run(transmitter, """
                const radio = new RadioMessageCall();
                radio.Message = "Packet radio check.";
                radio.Frequency = 133.0; // Mono
                call(TARGET_FREQ, TARGET_ADD, radio);
                log("packet-radio-transmitted");
                """);
        });

        await test.WaitForLog("packet-radio-transmitted");
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
            Assert.That(cassette.RecordedData.Select(entry => entry.Message),
                Is.EqualTo(new[] { "Packet radio check." })));
    }

    private static TapeCassetteComponent PreparePacketTape(PacketTest test)
    {
        var server = test.Pair.Server;
        var recorder = test.Spawn("TapeRecorderFilled");
        var cassette = server.System<ItemSlotsSystem>().GetItemOrNull(recorder, "cassette_tape");
        Assert.That(cassette, Is.Not.Null);
        var record = new SignalReceivedEvent("Record");
        server.EntMan.EventBus.RaiseLocalEvent(recorder, ref record);
        Assert.That(server.EntMan.HasComponent<ActiveTapeRecorderComponent>(recorder), Is.True);
        var tape = server.EntMan.GetComponent<TapeCassetteComponent>(cassette!.Value);
        Assert.That(tape.RecordedData, Is.Empty);
        return tape;
    }
}
