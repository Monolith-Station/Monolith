using System.Linq;
using Content.Shared._Mono.Body;
using Content.Shared.Actions;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Emp;
using Content.Shared.Inventory;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class ShiraseTest
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task HeadsetTakesOverWhenImplantGoesOffline(bool headsetFirst)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var body = server.System<SharedBodySystem>();
        var inventory = server.System<InventorySystem>();
        var actions = server.System<SharedActionsSystem>();
        var user = EntityUid.Invalid;
        var headset = EntityUid.Invalid;
        var implant = EntityUid.Invalid;
        var firstPing = EntityUid.Invalid;

        void AssertProvider(EntityUid provider)
        {
            var pings = actions.GetActions(user).Where(a => a.Comp.BaseEvent is TacticalPingEvent);
            Assert.That(pings.Select(a => a.Comp.Container), Is.EqualTo(new[] { provider }));
        }

        await server.WaitAssertion(() =>
        {
            user = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            headset = entities.SpawnAttachedTo("ClothingHeadsetShirase", map.GridCoords);
            implant = entities.SpawnAttachedTo("OrganMMCShirase", map.GridCoords);
            var head = body.GetBodyChildrenOfType(user, BodyPartType.Head).Single().Id;
            if (headsetFirst)
                Assert.That(inventory.TryEquip(user, headset, "ears"));
            Assert.That(body.InsertOrgan(head, implant, "neural"));
            if (!headsetFirst)
                Assert.That(inventory.TryEquip(user, headset, "ears"));

            AssertProvider(user);
            firstPing = entities.GetComponent<TacticalLinkComponent>(user).ActionId!.Value;
            Assert.That(server.System<SharedEmpSystem>().TryEmpEffects(implant, 5, TimeSpan.FromSeconds(0.5)));
            AssertProvider(headset);
        });

        await pair.RunSeconds(1f);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(firstPing), Is.False);
            AssertProvider(user);
            Assert.That(body.RemoveOrgan(implant));
            AssertProvider(headset);
            Assert.That(inventory.TryUnequip(user, "ears"));
            Assert.That(actions.GetActions(user).Any(a => a.Comp.BaseEvent is TacticalPingEvent), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NeuralImplantFollowsTransplantedHead()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var body = server.System<SharedBodySystem>();
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var donor = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var patient = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var head = body.GetBodyChildrenOfType(donor, BodyPartType.Head).Single().Id;
            var oldHead = body.GetBodyChildrenOfType(patient, BodyPartType.Head).Single().Id;
            var (donorTorso, donorSlot) = body.GetParentPartAndSlotOrNull(head)!.Value;
            var (torso, slot) = body.GetParentPartAndSlotOrNull(oldHead)!.Value;
            var implant = entities.SpawnAttachedTo("OrganMMCShirase", map.GridCoords);
            Assert.That(body.InsertOrgan(head, implant, "neural"));
            Assert.That(entities.HasComponent<TacticalLinkComponent>(donor));
            Assert.That(body.DetachPart(donorTorso, donorSlot, head));
            Assert.That(entities.HasComponent<TacticalLinkComponent>(donor), Is.False);
            Assert.That(body.DetachPart(torso, slot, oldHead));
            Assert.That(body.AttachPart(torso, slot, head));
            Assert.That(entities.HasComponent<TacticalLinkComponent>(patient));
            Assert.That(body.RemoveOrgan(implant));
            Assert.That(entities.HasComponent<TacticalLinkComponent>(patient), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
