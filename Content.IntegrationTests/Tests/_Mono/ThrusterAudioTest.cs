using System.Linq;
using System.Numerics;
using Content.Shared._Mono.Grid;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Content.Shared.Shuttles.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Audio.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class ThrusterAudioTest
{
    [Test]
    public async Task DistantEnginesReachHelm()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var client = pair.Client;
        var thrusters = server.System<Content.Server.Shuttles.Systems.ThrusterSystem>();
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var i = 0; i <= 70; i++)
                maps.SetTile(map.Grid, new Vector2i(i, 0), map.Tile.Tile);
            var viewer = server.EntMan.SpawnAttachedTo("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, viewer);
            server.EntMan.SpawnAttachedTo("DebugThruster", map.GridCoords.Offset(new Vector2(70, 0)));
        });
        await pair.RunTicksSync(8);
        await server.WaitAssertion(() =>
        {
            var shuttle = server.EntMan.GetComponent<Content.Server.Shuttles.Components.ShuttleComponent>(map.Grid);
            thrusters.EnableLinearThrustDirection(shuttle, DirectionFlag.South);
        });
        await pair.RunTicksSync(6);
        await client.WaitAssertion(() =>
        {
            var eyes = client.ResolveDependency<IEyeManager>();
            eyes.CurrentEye = new Eye { Position = map.MapCoords };
            var mix = client.ResolveDependency<IPrototypeManager>().Index<ShipAudioPrototype>("Default");
            var path = ((SoundPathSpecifier) mix.LargeBurn).Path.ToString();
            var mixer = client.System<Content.Client.Shuttles.ThrusterSystem>();
            mixer.FrameUpdate(0.2f);
            var audio = client.EntMan.EntityQuery<AudioComponent>().Single(a => a.FileName == path);
            Assert.That(audio.Params.Volume, Is.EqualTo(mix.LargeBurn.Params.Volume + mix.InteriorVolume));
            eyes.ClearCurrentEye();
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BankSharesStreamAndFades()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var client = pair.Client;
        var server = pair.Server;
        var engines = new EntityUid[4];
        await server.WaitAssertion(() =>
        {
            var appearance = server.System<SharedAppearanceSystem>();
            var maps = server.System<SharedMapSystem>();
            for (var i = 0; i < engines.Length; i++)
            {
                maps.SetTile(map.Grid, new Vector2i(i, 0), map.Tile.Tile);
                var uid = server.EntMan.SpawnAttachedTo("DebugThruster", map.GridCoords.Offset(new Vector2(i, 0)));
                engines[i] = uid;
                appearance.SetData(uid, ThrusterVisualState.State, true);
                appearance.SetData(uid, ThrusterVisualState.BurnPitch, (byte) 118);
                appearance.SetData(uid, ThrusterVisualState.Thrusting, true);
                server.System<Robust.Server.GameStates.PvsOverrideSystem>().AddGlobalOverride(uid);
            }
        });
        await pair.RunTicksSync(6);
        var mixer = client.System<Content.Client.Shuttles.ThrusterSystem>();
        var eyes = client.ResolveDependency<IEyeManager>();
        var mix = client.ResolveDependency<IPrototypeManager>().Index<ShipAudioPrototype>("Default");
        var path = ((SoundPathSpecifier) mix.MediumBurn).Path.ToString();
        AudioComponent[] Loops() => client.EntMan.EntityQuery<AudioComponent>()
            .Where(audio => audio.FileName == path).ToArray();
        await client.WaitAssertion(() =>
        {
            eyes.CurrentEye = new Eye { Position = map.MapCoords };
            client.System<AppearanceSystem>().FrameUpdate(0f);
            mixer.FrameUpdate(0.1f);
            mixer.FrameUpdate(0.1f);
            var streams = Loops();
            Assert.That(streams, Has.Length.EqualTo(1));
            Assert.That(streams[0].Params.Loop);
            Assert.That(streams[0].Params.Pitch, Is.EqualTo(1.18f).Within(0.001f));
        });
        await server.WaitAssertion(() =>
        {
            foreach (var uid in engines)
                server.System<SharedAppearanceSystem>().SetData(uid, ThrusterVisualState.Thrusting, false);
        });
        await pair.RunTicksSync(6);
        await client.WaitAssertion(() =>
        {
            client.System<AppearanceSystem>().FrameUpdate(0f);
            mixer.FrameUpdate(0.5f);
            eyes.ClearCurrentEye();
        });
        await pair.RunTicksSync(2);
        await client.WaitAssertion(() => Assert.That(Loops(), Is.Empty));
        await pair.CleanReturnAsync();
    }
}
