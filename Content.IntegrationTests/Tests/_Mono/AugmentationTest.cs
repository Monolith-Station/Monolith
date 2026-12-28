using System.Linq;
using Content.Server._Mono.Body;
using Content.Shared._Mono.Body;
using Content.Shared._Mono.PersonalShield;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Emp;
using Content.Shared.Inventory;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class AugmentationTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task DeferredTraumaOnlyHitsTheBody(bool shielded)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var body = server.System<SharedBodySystem>();
        var damage = server.System<DamageableSystem>();
        await server.WaitAssertion(() =>
        {
            var user = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var torso = body.GetBodyChildrenOfType(user, BodyPartType.Torso).Single().Id;
            var heart = body.GetBodyOrgans(user).Single(o => o.Component.SlotId == "heart").Id;
            var implant = entities.SpawnAttachedTo("OrganHeartMMCYuyo", map.GridCoords);
            Assert.That(body.RemoveOrgan(heart));
            Assert.That(body.InsertOrgan(torso, implant, "heart"));
            entities.EventBus.RaiseLocalEvent(user, new DeferTraumaEvent());
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = 20;
            damage.TryChangeDamage(user, hit, targetPart: TargetBodyPart.LeftArm, ignoreGlobalModifiers: true);
            var debt = entities.GetComponent<DeferredTraumaComponent>(user);
            Assert.That(debt.Stored.Float(), Is.EqualTo(10.5f));
            var patient = entities.GetComponent<DamageableComponent>(user);
            var previous = patient.Damage.DamageDict["Blunt"];
            var payment = debt.Stored / (float) debt.Remaining;
            var parts = body.GetBodyChildren(user).Select(p => entities.GetComponent<DamageableComponent>(p.Id)).ToArray();
            var before = parts.Select(p => p.TotalDamage).ToArray();
            if (shielded)
            {
                var suit = entities.SpawnAttachedTo("ClothingOuterHardsuitUIEnforcerMKII", map.GridCoords);
                Assert.That(server.System<InventorySystem>().TryEquip(user, suit, "outerClothing"));
                var shield = entities.GetComponent<PersonalShieldComponent>(suit);
                shield.Runtime = new PersonalShieldRuntime { Form = 1f, Charge = shield.Shield.MaxCharge };
                Assert.That(shield.IsUp);
            }
            Assert.That(body.RemoveOrgan(implant));
            server.System<TraumaReservoirSystem>().Update(0f);
            Assert.That(patient.Damage.DamageDict["Blunt"], Is.EqualTo(previous + payment));
            Assert.That(debt.Debt.GetTotal(), Is.EqualTo(debt.Stored - payment));
            Assert.That(parts.Select(p => p.TotalDamage), Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ImplantRemovalPreservesNativeEffects()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var body = server.System<SharedBodySystem>();
        await server.WaitAssertion(() =>
        {
            var user = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var torso = body.GetBodyChildrenOfType(user, BodyPartType.Torso).Single().Id;
            var buff = entities.EnsureComponent<DamageProtectionBuffComponent>(user);
            var armor = entities.SpawnAttachedTo("OrganDermalArmorPDV", map.GridCoords);
            Assert.That(body.InsertOrgan(torso, armor, "subdermal"));
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = 10;
            var delta = server.System<DamageableSystem>().TryChangeDamage(user, hit, ignoreGlobalModifiers: true);
            Assert.That(delta!.GetTotal().Float(), Is.EqualTo(9f));
            Assert.That(server.System<SharedEmpSystem>().TryEmpEffects(armor, 5, TimeSpan.FromSeconds(0.5)));
            Assert.That(entities.HasComponent<DermalArmorComponent>(user), Is.False);
            Assert.That(body.RemoveOrgan(armor));
            Assert.That(entities.GetComponent<DamageProtectionBuffComponent>(user), Is.SameAs(buff));

            var stamina = entities.GetComponent<StaminaComponent>(user);
            var slow = entities.GetComponent<SlowOnDamageComponent>(user);
            var heart = body.GetBodyOrgans(user).Single(o => o.Component.SlotId == "heart").Id;
            var implant = entities.SpawnAttachedTo("OrganPDVAdvancedHeart", map.GridCoords);
            Assert.That(body.RemoveOrgan(heart));
            Assert.That(body.InsertOrgan(torso, implant, "heart"));
            Assert.That(body.RemoveOrgan(implant));
            Assert.That(entities.GetComponent<StaminaComponent>(user), Is.SameAs(stamina));
            Assert.That(entities.GetComponent<SlowOnDamageComponent>(user), Is.SameAs(slow));
        });
        await pair.CleanReturnAsync();
    }
}
