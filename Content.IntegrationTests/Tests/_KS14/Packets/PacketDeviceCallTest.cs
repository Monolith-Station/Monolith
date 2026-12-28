using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Pair;
using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.Prototypes;
using Content.Shared._KS14.Packets;
using Content.Shared._KS14.Packets.BUI;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests._KS14.Packets;

[TestFixture, TestOf(typeof(PacketSystem))]
public sealed partial class PacketDeviceCallTest : GameTest
{
    // The packet system caches script engines and packet addresses until round cleanup.
    public override PoolSettings PoolSettings => new() { Dirty = true };

    [Test]
    public async Task ConfiguratorPreloadsRoundFrequenciesOnlyWhenEnabled()
    {
        await using var test = await StartPacketTest();
        await Server.WaitAssertion(() =>
        {
            var manual = test.Spawn("PacketNetworkConfigurator");
            Assert.That(SEntMan.GetComponent<PacketNetworkConfiguratorComponent>(manual).Frequencies, Is.Empty);
            var tool = SEntMan.SpawnAttachedTo(null, test.Coords);
            var config = new PacketNetworkConfiguratorComponent { AutoLoadFrequencies = true };
            SEntMan.AddComponent(tool, config);
            var packets = Server.System<PacketSystem>();
            Assert.That(config.Frequencies, Is.EquivalentTo(packets._frequencies.Values.Distinct()));
            Assert.That(config.Frequencies, Does.Contain(config.ActiveFrequency));
            Assert.That(config.FrequencyName, Is.EqualTo(packets.GetFrequency(config.ActiveFrequency).Id));
        });
    }

    [Test]
    public async Task CrossGridCallsRequireBothEndpointsToOptIn()
    {
        await using var test = await StartPacketTest();
        await Server.WaitAssertion(() =>
        {
            var packets = Server.System<PacketSystem>();
            var sender = test.Spawn("ComputerExecutor");
            var network = SEntMan.GetComponent<PacketNetworkComponent>(sender);
            var maps = Server.System<SharedMapSystem>();
            var grid = maps.CreateGridEntity(TestMap.MapId);
            maps.SetTile(grid, Vector2i.Zero, TestMap.Tile.Tile);
            var target = SEntMan.SpawnAttachedTo("GasPressurePump", new EntityCoordinates(grid, 0.5f, 0.5f));
            var receiver = SEntMan.GetComponent<PacketNetworkComponent>(target);
            bool CanSend() => packets.TryGetReceiver((sender, network), packets.GetFrequency(receiver.Frequency), receiver.Address, out _);
            receiver.IsGlobal = true;
            Assert.That(CanSend(), Is.False);
            SEntMan.GetComponent<PacketExecutorComponent>(sender).AllowCrossGrid = true;
            Assert.That(CanSend(), Is.True);
            receiver.IsGlobal = false;
            Assert.That(CanSend(), Is.False);
        });
    }

    private async Task<PacketTest> StartPacketTest()
    {
        var map = await Pair.CreateTestMap();
        PacketTest test = null;
        await Server.WaitPost(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            // Give unanchored devices room to settle without leaving the executor's grid.
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);

            test = new PacketTest(Pair, map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
        });
        return test;
    }

    private sealed class PacketTest : IAsyncDisposable
    {
        private const string ExecutorFrequency = "ExecutorFrequency";
        private const string FixtureFrequency = "TransmissionFrequency";
        private readonly EntityUid _executor;
        private readonly PacketSystem _packets;
        private readonly ISawmill _sawmill;
        private readonly LogCatcher _logs = new();

        public TestPair Pair { get; }
        public EntityCoordinates Coords { get; }

        public PacketTest(TestPair pair, EntityCoordinates coordinates)
        {
            Pair = pair;
            Coords = coordinates;
            _packets = Pair.Server.System<PacketSystem>();
            // The test map has no round ticker. Use deterministic values for the same frequency prototypes.
            var prototypes = Pair.Server.ResolveDependency<IPrototypeManager>();
            foreach (var frequency in prototypes.EnumeratePrototypes<PacketFrequencyPrototype>())
                _packets._frequencies.TryAdd(new ProtoId<PacketFrequencyPrototype>(frequency.ID), frequency.MinimalFrequency);

            _executor = Pair.Server.EntMan.SpawnAttachedTo("ComputerExecutor", Coords.Offset(new Vector2(-2, 0)));
            // Keep Jint's first-use allocations from masking the behavior of the device call under test.
            Pair.Server.EntMan.GetComponent<PacketExecutorComponent>(_executor).MemoryAllocation = 8 * 1024 * 1024;
            _sawmill = Pair.Server.ResolveDependency<ILogManager>().RootSawmill;
            _sawmill.AddHandler(_logs);
        }

        public EntityUid Spawn(string prototype) => Pair.Server.EntMan.SpawnAttachedTo(prototype, Coords);

        public void Run(EntityUid target, string script)
        {
            var entities = Pair.Server.EntMan;
            if (!entities.TryGetComponent<PacketNetworkComponent>(target, out var receiver))
            {
                // Some call targets have no packet component on their stock prototype.
                receiver = new PacketNetworkComponent { Frequency = FixtureFrequency };
                entities.AddComponent(target, receiver);
            }

            if (!receiver.ListeningFrequencies.Contains(ExecutorFrequency))
                receiver.ListeningFrequencies.Add(ExecutorFrequency);

            Assert.That(_packets.TryGetReceiver(receiver.Address, out var registered) && registered.Owner == target,
                Is.True, "The target must have a map-initialized packet address.");
            var program = $"const TARGET_FREQ = {_packets.GetFrequency(receiver.Frequency)}; "
                          + $"const TARGET_ADD = '{receiver.Address}';\n{script}";
            // Exercise the same server-side event handler as the executor's Execute button.
            entities.EventBus.RaiseLocalEvent(_executor, new StartExecutionMessage(program)
            {
                Actor = _executor,
                Entity = entities.GetNetEntity(_executor),
                UiKey = ExecutorUiKey.Key,
            });
        }

        public async Task WaitForLog(string expected)
        {
            var deadline = Stopwatch.StartNew();
            var marker = $"[@]: {expected}";
            string logged;
            do
            {
                await Pair.Server.WaitRunTicks(1);
                logged = string.Join("\n", _logs.CaughtLogs.Select(entry => entry.RenderMessage()));
                if (logged.Contains(marker, StringComparison.Ordinal))
                    return;

                // Jint's task interop and packet system-call wrapping also use wall-clock time.
                await Task.Delay(5);
            } while (deadline.Elapsed < TimeSpan.FromSeconds(4));

            Assert.That(logged, Does.Contain(marker), "Executor did not produce the expected log output.");
        }

        public async ValueTask DisposeAsync()
        {
            if (Pair.Server.IsAlive)
                await Pair.Server.WaitPost(() => _sawmill.RemoveHandler(_logs));
        }
    }
}
