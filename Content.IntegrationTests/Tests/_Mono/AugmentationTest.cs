using System.Linq;
using Content.Server._Mono.Body;
using Content.Shared._Mono.Body;
using Content.Shared._Mono.PersonalShield;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.ActionBlocker;
using Content.Shared.Actions;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Emp;
using Content.Shared.Inventory;
using Robust.Client.GameObjects;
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
    public async Task TraumaLockActiveOnFirstAppearance()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var body = pair.Server.System<SharedBodySystem>();
        var sprites = pair.Client.System<SpriteSystem>();
        var user = EntityUid.Invalid;
        var blocker = pair.Server.System<ActionBlockerSystem>();
        await pair.Server.WaitAssertion(() =>
        {
            user = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var torso = body.GetBodyChildrenOfType(user, BodyPartType.Torso).Single().Id;
            var implant = entities.SpawnAttachedTo("OrganMMCIwao", map.GridCoords);
            Assert.That(body.InsertOrgan(torso, implant, "subdermal"));
            Assert.That(blocker.CanMove(user));
            entities.EventBus.RaiseLocalEvent(user, new LockTraumaEvent());
            Assert.That(blocker.CanMove(user), Is.False);
        });

        await pair.RunUntilSynced();
        var wearer = pair.ToClientUid(user);
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(pair.Client.System<ActionBlockerSystem>().CanMove(wearer), Is.False);
            Assert.That(sprites.TryGetPostShader((wearer, null), "MieyoLock", out _));
        });

        await pair.Server.WaitAssertion(() =>
        {
            entities.EventBus.RaiseLocalEvent(user, new LockTraumaEvent());
            var implant = entities.GetComponent<TraumaLockComponent>(user);
            var action = entities.GetComponent<InstantActionComponent>(implant.ActionId!.Value);
            var cooldown = action.Cooldown!.Value;
            Assert.That(cooldown.End - cooldown.Start, Is.EqualTo(implant.Cooldown));
        });
        await pair.RunUntilSynced();
        await pair.Server.WaitAssertion(() => Assert.That(blocker.CanMove(user)));
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(pair.Client.System<ActionBlockerSystem>().CanMove(wearer));
            Assert.That(sprites.TryGetPostShader((wearer, null), "MieyoLock", out _), Is.False);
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
