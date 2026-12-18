using System.Numerics;
using Content.Server._Mono.Grid;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class GridImpactEffectsTest
{
    [Test]
    public async Task ShieldBurstIsCoalesced()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var effects = server.System<GridImpactEffectsSystem>();

        await server.WaitAssertion(() =>
        {
            var shield = entities.SpawnAttachedTo(null, map.GridCoords);
            entities.AddComponent<ShipShieldVisualsComponent>(shield);
            var emitter = new ShipShieldEmitterComponent { Shielded = map.Grid, Shield = shield };
            effects.ShieldHit(emitter, 1f, map.GridCoords, Vector2.UnitX);
            var state = entities.GetComponent<GridStructuralStressComponent>(map.Grid);
            var deadline = state.NextShieldRipple;
            for (var i = 1; i < 1000; i++)
                effects.ShieldHit(emitter, 1f, map.GridCoords, Vector2.UnitX);

            Assert.That(state.ShieldDamage, Is.EqualTo(999f));
            Assert.That(state.NextShieldRipple, Is.EqualTo(deadline));
            Assert.That(state.Stress, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SustainedFireAndRecovery()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var effects = server.System<GridImpactEffectsSystem>();

        await server.WaitAssertion(() =>
        {
            var projectile = entities.SpawnAttachedTo(null, map.GridCoords);
            var damage = new DamageSpecifier();
            damage.DamageDict["Structural"] = 150;
            effects.Projectile(map.Grid, projectile, map.MapCoords, damage, Vector2.UnitX, false);
            Assert.That(entities.HasComponent<GridStructuralStressComponent>(map.Grid), Is.False);

            entities.AddComponent<ShipWeaponProjectileComponent>(projectile);
            effects.Projectile(map.Grid, projectile, map.MapCoords, damage, Vector2.UnitX, false);
            var state = entities.GetComponent<GridStructuralStressComponent>(map.Grid);
            var firstHit = state.Stress;
            Assert.That(firstHit, Is.Positive);
            effects.Projectile(map.Grid, projectile, map.MapCoords, damage, Vector2.UnitX, false);
            Assert.That(state.Stress, Is.GreaterThan(firstHit));
        });

        await server.WaitRunTicks(60);
        await server.WaitAssertion(() =>
            Assert.That(entities.HasComponent<GridStructuralStressComponent>(map.Grid), Is.False));
        await pair.CleanReturnAsync();
    }
}
