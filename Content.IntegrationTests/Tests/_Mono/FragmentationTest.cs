using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Mono.ArmorPlate;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Inventory;
using Content.Shared.Projectiles;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class FragmentationTest
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task FragmentHitsPlateOrOneBodyPart(bool armored)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var coords = new EntityCoordinates(map.MapUid, 12, 10);
            var target = em.SpawnAttachedTo("MobHuman", coords);
            em.GetComponent<TargetingComponent>(target).TargetOdds = new() { [TargetBodyPart.Torso] = 1f };
            EntityUid plate = default;
            if (armored)
            {
                var holder = em.SpawnAttachedTo("ClothingBackpack", coords);
                em.EnsureComponent<ArmorPlateHolderComponent>(holder);
                plate = em.SpawnAttachedTo("ArmorPlateBlunt_Slash", coords);
                Assert.That(server.System<SharedStorageSystem>().Insert(holder, plate, out _, playSound: false));
                Assert.That(server.System<InventorySystem>().TryEquip(target, holder, "back"));
            }

            var shot = em.SpawnAttachedTo("PelletClusterRubber", new EntityCoordinates(map.MapUid, 10, 10));
            var pellet = em.GetComponent<ProjectileComponent>(shot);
            var damage = pellet.Damage["Blunt"];
            server.System<SharedGunSystem>().ShootProjectile(shot, Vector2.UnitX, Vector2.Zero, null);
            var physics = server.System<SharedPhysicsSystem>();
            for (var i = 0; i < 12 && !pellet.ProjectileSpent; i++)
                physics.Update(1f / 60);

            Assert.That(pellet.ProjectileSpent);
            var hits = server.System<SharedBodySystem>().GetBodyChildren(target)
                .Count(part => em.TryGetComponent<DamageableComponent>(part.Id, out var bodyPart) && bodyPart.TotalDamage > 0);
            Assert.That(hits, Is.EqualTo(armored ? 0 : 1));
            Assert.That(em.GetComponent<DamageableComponent>(armored ? plate : target).Damage["Blunt"], Is.EqualTo(damage));
            if (armored)
                Assert.That(em.GetComponent<DamageableComponent>(target).Damage["Blunt"].Float(), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("GrenadeStinger", 30)]
    [TestCase("Thruster", 2)]
    public async Task FragmentsOutliveTheirSource(string prototype, int count)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var (server, client) = pair;
        var em = server.EntMan;
        var fragments = new List<NetEntity>();
        EntityUid source = default;
        await server.WaitAssertion(() =>
        {
            source = em.SpawnAttachedTo(prototype, map.GridCoords);
            if (prototype == "Thruster")
            {
                var damage = new DamageSpecifier { DamageDict = { ["Blunt"] = 1000 } };
                server.System<DamageableSystem>().TryChangeDamage(source, damage, ignoreResistances: true);
            }
            else
                server.System<TriggerSystem>().Trigger(source);

            var query = em.EntityQueryEnumerator<ProjectileComponent, PhysicsComponent>();
            while (query.MoveNext(out var uid, out _, out var body))
            {
                Assert.That(body.LinearVelocity.LengthSquared(), Is.Positive);
                fragments.Add(em.GetNetEntity(uid));
            }
            Assert.That(fragments, Has.Count.EqualTo(count));
        });

        await pair.RunTicksSync(4);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.Deleted(source), Is.True);
            CheckFragments(em);
        });
        await client.WaitAssertion(() => CheckFragments(client.EntMan));
        await pair.CleanReturnAsync();

        void CheckFragments(IEntityManager manager)
        {
            foreach (var net in fragments)
            {
                var projectile = manager.GetComponent<ProjectileComponent>(manager.GetEntity(net));
                Assert.That(projectile.Shooter, Is.Null);
                Assert.That(projectile.Weapon, Is.Null);
            }
        }
    }
}
