using System.Linq;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Shared.Body.Organ;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class StomachReplicationTest
{
    public sealed class Changes : EntitySystem
    {
        public EntityUid Child;
        public EntityUid Container;
        public int ChildEvents;
        public int ContainerEvents;

        public override void Initialize()
        {
            SubscribeLocalEvent<SolutionComponent, SolutionChangedEvent>(OnChild);
            SubscribeLocalEvent<OrganComponent, SolutionContainerChangedEvent>(OnContainer);
        }

        private void OnChild(Entity<SolutionComponent> ent, ref SolutionChangedEvent args)
        {
            if (ent.Owner == Child)
                ChildEvents++;
        }

        private void OnContainer(Entity<OrganComponent> ent, ref SolutionContainerChangedEvent args)
        {
            if (ent.Owner == Container && args.SolutionId == StomachSystem.DefaultSolutionName)
                ContainerEvents++;
        }
    }

    [Test]
    public async Task IdleStomachPreservesRealChangesAndPendingDigestion()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var changes = server.System<Changes>();
        Entity<StomachComponent> stomach = default;
        Entity<SolutionComponent> soln = default;
        GameTick dirty = default;
        TimeSpan next = default;

        await server.WaitAssertion(() =>
        {
            var human = server.EntMan.Spawn("MobHuman", map.MapCoords);
            var organ = server.System<BodySystem>().GetBodyOrganEntityComps<StomachComponent>(human).Single();
            stomach = (organ.Owner, organ.Comp1);
            Assert.That(solutions.TryGetSolution(stomach.Owner, StomachSystem.DefaultSolutionName, out var child));
            soln = child.Value;
            Assert.That(soln.Comp.Solution.Contents, Is.Empty);
            dirty = soln.Comp.LastModifiedTick;
            next = stomach.Comp.NextUpdate;
            changes.Child = soln.Owner;
            changes.Container = stomach.Owner;
            changes.ChildEvents = changes.ContainerEvents = 0;
        });

        await pair.RunSeconds(2.25f);
        var clientUid = pair.ToClientUid(soln.Owner);
        await server.WaitAssertion(() =>
        {
            Assert.That(stomach.Comp.NextUpdate, Is.EqualTo(next + 2 * stomach.Comp.UpdateInterval));
            Assert.That(changes.ChildEvents, Is.EqualTo(2));
            Assert.That(changes.ContainerEvents, Is.EqualTo(2));
            Assert.That(soln.Comp.LastModifiedTick, Is.EqualTo(dirty));
            solutions.SetTemperature(soln, 310.125f);
            Assert.That(soln.Comp.LastModifiedTick, Is.GreaterThan(dirty));
            dirty = soln.Comp.LastModifiedTick;
        });

        await pair.RunSeconds(1.25f);
        await pair.Client.WaitAssertion(() =>
        {
            var current = pair.Client.EntMan.GetComponent<SolutionComponent>(clientUid);
            Assert.That(current.Solution.Temperature, Is.EqualTo(310.125f));
        });
        await server.WaitAssertion(() =>
        {
            Assert.That(soln.Comp.LastModifiedTick, Is.EqualTo(dirty));
            Assert.That(server.System<StomachSystem>().TryTransferSolution(stomach.Owner, new Solution("Water", 1)));
        });

        await pair.RunUntilSynced();
        await pair.Client.WaitAssertion(() =>
        {
            var current = pair.Client.EntMan.GetComponent<SolutionComponent>(clientUid);
            Assert.That(current.Solution.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(1)));
        });
        TimeSpan age = default;
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            var before = soln.Comp.LastModifiedTick;
            solutions.RemoveAllSolution(soln);
            Assert.That(soln.Comp.LastModifiedTick, Is.GreaterThan(before));
            age = stomach.Comp.ReagentDeltas.Single().Lifetime;
        });
        await pair.RunSeconds(1.25f);
        await server.WaitAssertion(() => Assert.That(stomach.Comp.ReagentDeltas.Single().Lifetime, Is.GreaterThan(age)));
        await pair.Client.WaitAssertion(() =>
        {
            var current = pair.Client.EntMan.GetComponent<SolutionComponent>(clientUid);
            Assert.That(current.Solution.Contents, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }
}
