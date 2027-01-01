using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Projectiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class ProjectileSweepTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task LaunchFilters(bool requireTarget)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string prototype, float x) => em.SpawnAttachedTo(prototype,
                new EntityCoordinates(map.MapUid, new Vector2(x, 10)));

            var shooter = Spawn("MobHuman", 11);
            var weapon = Spawn("MobHuman", 12);
            var friendly = Spawn("MobHuman", 13);
            var optional = Spawn("MobHuman", 14);
            var backstop = Spawn("MobHuman", 15);
            var shot = Spawn("Bullet762x39mmFMJ", 10);
            var projectile = em.GetComponent<ProjectileComponent>(shot);
            projectile.Shooter = shooter;
            projectile.Weapon = weapon;
            projectile.LaunchOffset = new Vector2(6, 0);
            em.EnsureComponent<ProjectileGridPhaseComponent>(shot).SourceGrid = map.Grid.Owner;
            em.EnsureComponent<ProjectileGridPhaseComponent>(friendly).SourceGrid = map.Grid.Owner;
            em.RemoveComponent<RequireProjectileTargetComponent>(optional);
            if (requireTarget)
                em.AddComponent<RequireProjectileTargetComponent>(optional);

            var physics = server.System<SharedPhysicsSystem>();
            physics.SetLinearVelocity(shot, new Vector2(60, 0));
            physics.Update(1f / 60);
            Assert.That(projectile.LaunchOffset, Is.EqualTo(Vector2.Zero));
            Assert.That(projectile.ProjectileSpent, Is.True);
            foreach (var body in new[] { shooter, weapon, friendly, optional, backstop })
            {
                var damage = em.GetComponent<DamageableComponent>(body).Damage["Piercing"].Float();
                Assert.That(damage, Is.EqualTo(body == (requireTarget ? backstop : optional) ? 25 : 0));
            }
        });
        await pair.CleanReturnAsync();
    }
}
