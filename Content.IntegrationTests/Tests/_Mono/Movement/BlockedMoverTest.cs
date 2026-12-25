using System.Linq;
using Content.Server.Body.Components;
using Content.Server.Physics.Controllers;
using Content.Shared.Body.Systems;
using Content.Shared.Interaction.Components;
using Content.Shared.Movement.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Mono.Movement;

public sealed class BlockedMoverTest
{
    [Test]
    public async Task BrainLeavesRosterUntilNeeded()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var controller = server.System<MoverController>();
        var session = server.PlayerMan.GetSessionById(pair.Client.User!.Value);
        var human = EntityUid.Invalid;
        var brain = EntityUid.Invalid;

        await server.WaitAssertion(() =>
        {
            human = em.SpawnAttachedTo("MobHuman", map.GridCoords);
            brain = server.System<SharedBodySystem>().GetBodyOrgans(human)
                .Single(organ => em.HasComponent<BrainComponent>(organ.Id)).Id;
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(human));
            Assert.That(em.HasComponent<InputMoverComponent>(brain));
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain), Is.False);
            server.System<SharedMapSystem>().SetPaused(map.MapId, true);
            server.System<SharedMapSystem>().SetPaused(map.MapId, false);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain), Is.False);
            controller.SetRelay(brain, human);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain));
            Assert.That(em.GetComponent<ActiveInputMoverComponent>(human).RelayedFrom, Is.EqualTo(brain));
            em.RemoveComponentDeferred<RelayInputMoverComponent>(brain);
        });

        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain), Is.False);
            Assert.That(em.GetComponent<ActiveInputMoverComponent>(human).RelayedFrom, Is.Null);
            Assert.That(em.GetComponent<InputMoverComponent>(brain).CanMove, Is.False);
            controller.SetRelay(human, brain);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain));
        });
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            em.RemoveComponent<RelayInputMoverComponent>(human);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain), Is.False);
            Assert.That(em.GetComponent<InputMoverComponent>(brain).CanMove, Is.False);
            server.PlayerMan.SetAttachedEntity(session, brain);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain));
            server.PlayerMan.SetAttachedEntity(session, null);
        });

        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(brain), Is.False);
            var loose = em.SpawnAttachedTo("OrganAnimalBrain", map.GridCoords);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(loose), Is.False);
            em.RemoveComponent<BlockMovementComponent>(loose);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(loose));
            Assert.That(em.GetComponent<InputMoverComponent>(loose).CanMove);
            em.AddComponent<BlockMovementComponent>(loose);
            Assert.That(em.HasComponent<ActiveInputMoverComponent>(loose), Is.False);
            Assert.That(em.GetComponent<InputMoverComponent>(loose).CanMove, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
