using System.Numerics;
using Content.Server._Mono.Grid;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class GridImpactEffectsTest
{
    [Test]
    public async Task ShieldBurstPreservesContactsAndLimitsSound()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var effects = server.System<GridImpactEffectsSystem>();
        var shield = EntityUid.Invalid;
        var chain = new ChainShape();

        await server.WaitAssertion(() =>
        {
            var viewer = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, viewer);
            shield = entities.SpawnAttachedTo("ShipShield", map.GridCoords);
            entities.AddComponent<PhysicsComponent>(shield);
            chain.CreateLoop(Vector2.Zero, 35f);
            Assert.That(server.System<FixtureSystem>().TryCreateFixture(shield, chain, "shield", hard: false));
        });
        await pair.RunTicksSync(6);
        await server.WaitAssertion(() =>
        {
            var uid = entities.SpawnAttachedTo(null, map.GridCoords);
            var emitter = entities.AddComponent<ShipShieldEmitterComponent>(uid);
            emitter.Shielded = map.Grid;
            emitter.Shield = shield;
            var damage = new DamageSpecifier();
            damage.DamageDict["Radiation"] = 600;
            var hit = new ShieldDeflectedHitscanEvent(damage, map.GridCoords, Vector2.UnitX, null);
            entities.EventBus.RaiseLocalEvent(uid, ref hit);
            var state = entities.GetComponent<GridStructuralStressComponent>(map.Grid);
            var deadline = state.NextShieldSound;
            Assert.That(deadline, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(emitter.Damage, Is.EqualTo(600f));
            effects.ShieldHit(emitter, 1f, map.GridCoords, -Vector2.UnitX);
            var blast = new ExplosiveComponent { TotalIntensity = 100f };
            effects.ShieldHit(emitter, 0f, map.GridCoords, Vector2.UnitY, blast);
            blast.TotalIntensity = 1000f;
            effects.ShieldHit(emitter, 0f, map.GridCoords, Vector2.UnitY, blast);
            effects.ShieldHit(emitter, 600f, map.GridCoords, Vector2.UnitY, blast);
            for (var i = 5; i < 1000; i++)
                effects.ShieldHit(emitter, 1f, map.GridCoords, Vector2.UnitX);

            Assert.That(state.Contacts, Has.Count.EqualTo(1000));
            Assert.That(state.Contacts[0].Vertex, Is.Zero);
            Assert.That(state.Contacts[1].Vertex, Is.EqualTo(chain.Count / 2));
            Assert.That(state.Contacts[0].Strength, Is.GreaterThan(state.Contacts[1].Strength));
            Assert.That(state.Contacts[3].Strength, Is.GreaterThan(state.Contacts[2].Strength));
            Assert.That(state.Contacts[4].Strength, Is.GreaterThan(state.Contacts[3].Strength));
            Assert.That(state.NextShieldSound, Is.EqualTo(deadline));
            Assert.That(state.Stress, Is.Zero);
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
            Assert.That(entities.GetComponent<GridStructuralStressComponent>(map.Grid).Contacts, Is.Empty));
        await pair.Client.WaitAssertion(() =>
        {
            var overlay = pair.Client.ResolveDependency<IOverlayManager>().GetOverlay<Content.Client._Mono.Grid.GridImpactOverlay>();
            Assert.That(overlay.ActiveCount, Is.EqualTo(24));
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
