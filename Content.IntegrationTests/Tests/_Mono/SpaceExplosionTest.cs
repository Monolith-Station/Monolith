using System.Collections.Generic;
using System.Numerics;
using Content.Server.Explosion.EntitySystems;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class SpaceExplosionTest
{
    [Test]
    public async Task MultipleFixturesTakeOneHit()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var target = em.SpawnAttachedTo("MobHuman", new EntityCoordinates(map.MapUid, 5.1f, 5.5f));
            var fixtures = server.System<FixtureSystem>();
            Assert.That(fixtures.TryCreateFixture(target, new PhysShapeCircle(0.3f), "extra"));
            var lookup = em.GetComponent<BroadphaseComponent>(map.MapUid);
            var processed = new HashSet<EntityUid>();
            var damage = new DamageSpecifier { DamageDict = { ["Blunt"] = 5 } };
            var explosions = server.System<ExplosionSystem>();
            void Explode(int x) => explosions.ExplodeSpace((map.MapUid, lookup), Matrix3x2.Identity,
                Matrix3x2.Identity, new Vector2i(x, 5), 1f, damage, map.MapCoords, processed, "Default", null, null);

            Explode(4);
            Assert.That(processed, Does.Not.Contain(target));
            Explode(5);
            Assert.That(processed, Does.Contain(target));
            Assert.That(em.GetComponent<DamageableComponent>(target).Damage["Blunt"].Float(), Is.EqualTo(5));
        });
        await pair.CleanReturnAsync();
    }
}
