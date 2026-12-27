using System.Linq;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SpawnDamageTest
{
    [Test]
    public async Task CartridgesKeepSeparateDamageAndPickUpChangedGroups()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var pos = new EntityCoordinates(map.MapUid, 2, 2);
        await server.WaitAssertion(() =>
        {
            DamageableComponent Spawn()
            {
                return em.GetComponent<DamageableComponent>(em.SpawnAttachedTo("30mmCartridge", pos));
            }

            var first = Spawn();
            var types = first.Damage.DamageDict.Keys.ToArray();
            var groups = first.DamagePerGroup.Keys.ToArray();
            for (var i = 0; i < 12; i++)
                em.DeleteEntity(em.SpawnAttachedTo("30mmCartridge", pos));

            var previous = Spawn();
            var fresh = Spawn();
            previous.Damage.DamageDict.Clear();
            previous.DamagePerGroup.Clear();
            Assert.That(fresh.Damage.DamageDict.Keys, Is.EqualTo(types));
            Assert.That(fresh.DamagePerGroup.Keys, Is.EqualTo(groups));
            Assert.That(fresh.Damage.GetTotal(), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(fresh.DamagePerGroup, Is.EqualTo(fresh.Damage.GetDamagePerGroup(server.ProtoMan)));

            var damaged = em.CreateEntityUninitialized("30mmCartridge", pos);
            var damage = em.GetComponent<DamageableComponent>(damaged);
            damage.Damage.DamageDict.Add("Piercing", FixedPoint2.New(13));
            em.InitializeAndStartEntity(damaged, map.MapId);
            Assert.That(damage.TotalDamage, Is.EqualTo(FixedPoint2.New(13)));
            Assert.That(damage.DamagePerGroup["Brute"], Is.EqualTo(FixedPoint2.New(13)));

            var container = server.ProtoMan.Index<DamageContainerPrototype>(first.DamageContainerID!.Value);
            var brute = server.ProtoMan.Index<DamageGroupPrototype>("Brute");
            var old = brute.DamageTypes.IndexOf("Piercing");
            Assert.That(old, Is.GreaterThanOrEqualTo(0));
            var originalTypes = container.SupportedTypes;
            try
            {
                brute.DamageTypes[old] = "Poison";
                var changed = Spawn();
                Assert.That(changed.Damage.DamageDict.ContainsKey("Piercing"), Is.False);
                Assert.That(changed.Damage.DamageDict.ContainsKey("Poison"), Is.True);
                Assert.That(changed.DamagePerGroup, Is.EqualTo(changed.Damage.GetDamagePerGroup(server.ProtoMan)));
                container.SupportedTypes = [..originalTypes, "Radiation"];
                Assert.That(Spawn().Damage.DamageDict.ContainsKey("Radiation"), Is.True);
                Assert.That(fresh.Damage.DamageDict.Keys, Is.EqualTo(types));
            }
            finally
            {
                brute.DamageTypes[old] = "Piercing";
                container.SupportedTypes = originalTypes;
            }
        });
        await pair.CleanReturnAsync();
    }
}
