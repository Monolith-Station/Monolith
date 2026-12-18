using System.Linq;
using Content.Client._Mono.Explosion;
using Content.Client.Explosion;
using ServerExplosionSystem = Content.Server.Explosion.EntitySystems.ExplosionSystem;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class ExplosionFrontTest
{
    [Test]
    public async Task ExplosionScaleAndFireInterior()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var client = pair.Client;
        var explosions = server.System<ServerExplosionSystem>();
        await server.WaitAssertion(() =>
        {
            explosions.QueueExplosion(map.MapCoords, "Default", 10f, 5f, 100f, null);
            explosions.QueueExplosion(map.MapCoords.Offset(-20, 0), "Cryo", 150f, 5f, 100f, null);
            explosions.QueueExplosion(map.MapCoords.Offset(-40, 0), "Radioactive", 150f, 5f, 100f, null);
            explosions.QueueExplosion(map.MapCoords.Offset(60, 0), "HardBomb", 100000f, 5f, 100f, null);
        });
        await pair.RunTicksSync(10);
        ExplosionVisualsTexturesComponent[] blasts = [];
        await client.WaitAssertion(() =>
        {
            blasts = client.EntMan.EntityQuery<ExplosionVisualsTexturesComponent>().OrderBy(b => b.Radius).ToArray();
            Assert.That(blasts, Has.Length.EqualTo(4));
            Assert.That(blasts[0].Radius, Is.LessThan(4f));
            Assert.That(blasts.Any(b => b.FireColor == Color.Blue), Is.True);
            Assert.That(blasts.Any(b => b.FireColor == Color.Green), Is.True);
            Assert.That(blasts[^1].Radius, Is.GreaterThan(18f));
            Assert.That(blasts[^1].FireFrames, Is.Not.Empty);

            using var front = new ExplosionFront(client.ProtoMan);
            front.AddTile(Vector2i.Zero);
            Assert.That(front.IsInterior(Vector2i.Zero), Is.False);
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                front.AddTile(new Vector2i(x, y));
            Assert.That(front.IsInterior(Vector2i.Zero), Is.True);
            Assert.That(front.IsInterior(Vector2i.Right), Is.False);
        });
        var tickRate = client.ResolveDependency<IGameTiming>().TickRate;
        for (var i = 0; i < tickRate && blasts[^1].Finished == null; i++)
            await pair.RunTicksSync(1);
        await pair.RunTicksSync(tickRate / 2);
        await client.WaitAssertion(() =>
        {
            foreach (var blast in blasts)
            {
                Assert.That(blast.Finished, Is.Not.Null, $"Blast radius {blast.Radius} never finished expanding");
                Assert.That(blast.FireStrength, Is.Zero, $"Blast radius {blast.Radius}, cooling {blast.Cooling}");
                Assert.That(client.EntMan.EntityExists(blast.LightEntity), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }
}
