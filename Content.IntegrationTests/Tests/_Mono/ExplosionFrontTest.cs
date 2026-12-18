using System.Linq;
using Content.Client._Mono.Explosion;
using Content.Client.Explosion;
using ServerExplosionSystem = Content.Server.Explosion.EntitySystems.ExplosionSystem;
using Robust.Shared.Maths;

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
            explosions.QueueExplosion(map.MapCoords.Offset(60, 0), "HardBomb", 100000f, 5f, 100f, null);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var blasts = client.EntMan.EntityQuery<ExplosionVisualsTexturesComponent>().OrderBy(b => b.Radius).ToArray();
            Assert.That(blasts, Has.Length.EqualTo(2));
            Assert.That(blasts[0].Radius, Is.LessThan(4f));
            Assert.That(blasts[1].Radius, Is.GreaterThan(18f));
            Assert.That(blasts[1].FireFrames, Is.Not.Empty);

            using var front = new ExplosionFront(client.ProtoMan);
            front.AddTile(Vector2i.Zero);
            Assert.That(front.IsInterior(Vector2i.Zero), Is.False);
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                front.AddTile(new Vector2i(x, y));
            Assert.That(front.IsInterior(Vector2i.Zero), Is.True);
            Assert.That(front.IsInterior(Vector2i.Right), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
