using Content.Server._EinsteinEngines.Silicon;
using Content.Server._EinsteinEngines.Silicon.Death;
using Content.Server.Sound;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Content.Shared.Sound.Components;
using Robust.Shared.Audio;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class IdleReplicationTest
{
    [Test]
    public async Task DrainBuffer()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var solutions = server.System<SharedSolutionContainerSystem>();
        Entity<SolutionComponent> buffer = default;
        GameTick dirty = default;
        await server.WaitAssertion(() =>
        {
            var uid = server.EntMan.Spawn("FloorDrain", map.MapCoords);
            var drain = server.EntMan.GetComponent<DrainComponent>(uid);
            Assert.That(drain.AutoDrain);
            Assert.That(solutions.TryGetSolution(uid, drain.SolutionName, out var child));
            buffer = child.Value;
            dirty = buffer.Comp.LastModifiedTick;
        });
        await pair.RunSeconds(2.1f);
        await server.WaitAssertion(() =>
        {
            Assert.That(buffer.Comp.LastModifiedTick, Is.EqualTo(dirty));
            Assert.That(solutions.TryAddReagent(buffer, "Water", FixedPoint2.New(6)));
            dirty = buffer.Comp.LastModifiedTick;
        });
        await pair.RunUntilSynced();
        var client = pair.ToClientUid(buffer.Owner);
        await pair.Client.WaitAssertion(() =>
            Assert.That(pair.Client.EntMan.GetComponent<SolutionComponent>(client).Solution.Volume, Is.GreaterThan(FixedPoint2.Zero)));
        await pair.RunSeconds(2.1f);
        await server.WaitAssertion(() =>
        {
            Assert.That(buffer.Comp.LastModifiedTick, Is.GreaterThan(dirty));
            Assert.That(buffer.Comp.Solution.Contents, Is.Empty);
        });
        await pair.Client.WaitAssertion(() =>
            Assert.That(pair.Client.EntMan.GetComponent<SolutionComponent>(client).Solution.Contents, Is.Empty));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RepeatingSound()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var sounds = server.System<EmitSoundSystem>();
        EntityUid uid = default;
        SpamEmitSoundComponent sound = null!;
        GameTick dirty = default;
        TimeSpan next = default;
        await server.WaitAssertion(() =>
        {
            uid = server.EntMan.Spawn(null, map.MapCoords);
            sound = server.EntMan.AddComponent<SpamEmitSoundComponent>(uid);
            sound.MinInterval = sound.MaxInterval = TimeSpan.FromSeconds(0.5);
            sounds.SetEnabled((uid, sound), false);
            sounds.SetEnabled((uid, sound), true);
            dirty = sound.LastModifiedTick;
            next = sound.NextSound;
        });
        await pair.RunSeconds(1.25f);
        var client = pair.ToClientUid(uid);
        await server.WaitAssertion(() =>
        {
            Assert.That(sound.NextSound, Is.GreaterThan(next));
            Assert.That(sound.LastModifiedTick, Is.EqualTo(dirty));
            sounds.SetEnabled((uid, sound), false);
            next = sound.NextSound;
        });
        await pair.RunSeconds(1.25f);
        await pair.Client.WaitAssertion(() =>
            Assert.That(pair.Client.EntMan.GetComponent<SpamEmitSoundComponent>(client).Enabled, Is.False));
        await server.WaitAssertion(() =>
        {
            Assert.That(sound.NextSound, Is.EqualTo(next));
            sounds.SetEnabled((uid, sound), true);
            Assert.That(sound.NextSound, Is.GreaterThan(next));
        });
        await pair.RunUntilSynced();
        await pair.Client.WaitAssertion(() =>
            Assert.That(pair.Client.EntMan.GetComponent<SpamEmitSoundComponent>(client).Enabled, Is.True));

        const string path = "/Audio/Effects/Fluids/slosh.ogg";
        await server.WaitAssertion(() =>
        {
            var drained = server.EntMan.AddComponent<SiliconEmitSoundOnDrainedComponent>(uid);
            drained.Sound = new SoundPathSpecifier(path);
            server.EntMan.EventBus.RaiseLocalEvent(uid, new SiliconChargeDeathEvent(uid, null, uid));
        });
        await pair.RunUntilSynced();
        await pair.Client.WaitAssertion(() =>
        {
            var current = pair.Client.EntMan.GetComponent<SpamEmitSoundComponent>(client);
            Assert.That((current.Sound as SoundPathSpecifier)?.Path.ToString(), Is.EqualTo(path));
        });
        await pair.CleanReturnAsync();
    }
}
