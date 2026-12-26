using System.Collections.Generic;
using System.Linq;
using Content.Server.Fluids.EntitySystems;
using Content.Server.Spreader;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reaction;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class PuddleSpreadTest
{
    [Test]
    public async Task ConsecutiveSpreadsKeepTheirOwnTilesAndNeighbors()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var tiles = server.System<SharedMapSystem>();
        var puddles = server.System<PuddleSystem>();
        TileRef Tile(int x) => tiles.GetTileRef(map.Grid, new Vector2i(x, 0));

        await server.WaitAssertion(() =>
        {
            for (var x = 1; x < 8; x++)
                tiles.SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);

            foreach (var x in new[] { 2, 5 })
                server.EntMan.SpawnAttachedTo("WallReinforced", tiles.GridTileToLocal(map.Grid, map.Grid.Comp, Tile(x).GridIndices));

            foreach (var (x, volume) in new[] { (0, 40), (4, 50), (6, 34), (7, 6) })
                Assert.That(puddles.TrySpillAt(Tile(x), new Solution("Wine", volume), out _, false));
        });

        await pair.RunSeconds(1.25f);
        await server.WaitAssertion(() =>
        {
            foreach (var (x, volume) in new[] { (0, 20), (1, 20), (3, 30), (4, 20), (6, 20), (7, 20) })
            {
                Assert.That(puddles.TryGetPuddle(Tile(x), out var uid), $"Missing puddle at {x}");
                Assert.That(puddles.CurrentVolume(uid), Is.EqualTo(FixedPoint2.New(volume)), $"Tile {x}");
                Assert.That(server.EntMan.HasComponent<ActiveEdgeSpreaderComponent>(uid), Is.EqualTo(x is 1 or 3 or 6));
            }

            Assert.That(puddles.TryGetPuddle(Tile(2), out _), Is.False);
            Assert.That(puddles.TryGetPuddle(Tile(5), out _), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FourWaySpillRefillsTheSameNeighborsAcrossTicks()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var tiles = server.System<SharedMapSystem>();
        var puddles = server.System<PuddleSystem>();
        Vector2i[] offsets = [new(0, 1), new(1, 0), new(0, -1), new(-1, 0)];
        var neighbors = new Dictionary<Vector2i, EntityUid>();
        EntityUid center = default;
        await server.WaitAssertion(() =>
        {
            foreach (var offset in offsets)
                tiles.SetTile(map.Grid, offset, map.Tile.Tile);

            Assert.That(puddles.TrySpillAt(map.Tile, new Solution("Wine", 60), out center, false));
        });

        await pair.RunSeconds(1.25f);
        await server.WaitAssertion(() =>
        {
            Assert.That(puddles.CurrentVolume(center), Is.EqualTo(FixedPoint2.New(20)));
            foreach (var offset in offsets)
            {
                Assert.That(puddles.TryGetPuddle(tiles.GetTileRef(map.Grid, offset), out var uid));
                Assert.That(puddles.CurrentVolume(uid), Is.EqualTo(FixedPoint2.New(10)), $"Tile {offset}");
                neighbors.Add(offset, uid);
            }
        });

        foreach (var (added, expected) in new[] { (40, 20), (20, 24), (20, 28) })
        {
            await server.WaitAssertion(() =>
                Assert.That(puddles.TryAddSolution(center, new Solution("Wine", added), false)));
            await pair.RunSeconds(1f);
            await server.WaitAssertion(() =>
            {
                Assert.That(puddles.CurrentVolume(center), Is.EqualTo(FixedPoint2.New(expected)));
                foreach (var (offset, uid) in neighbors)
                {
                    Assert.That(puddles.TryGetPuddle(tiles.GetTileRef(map.Grid, offset), out var current));
                    Assert.That(current, Is.EqualTo(uid));
                    Assert.That(puddles.CurrentVolume(uid), Is.EqualTo(FixedPoint2.New(expected)), $"Tile {offset}");
                }
            });
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task KudzuAndSmokeSpreadIndependentlyOnTheSameGrid()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var tiles = server.System<SharedMapSystem>();
        var middle = new Vector2i(1, 0);
        var end = new Vector2i(2, 0);
        EntityUid smoke = default;
        await server.WaitAssertion(() =>
        {
            tiles.SetTile(map.Grid, middle, map.Tile.Tile);
            tiles.SetTile(map.Grid, end, map.Tile.Tile);
            var plant = server.EntMan.SpawnAttachedTo("Kudzu", map.GridCoords);
            var kudzu = server.EntMan.GetComponent<KudzuComponent>(plant);
            kudzu.GrowthLevel = 3;
            kudzu.SpreadChance = 1f;
            smoke = server.EntMan.SpawnAttachedTo("Smoke", tiles.GridTileToLocal(map.Grid, map.Grid.Comp, middle));
            server.System<SmokeSystem>().StartSmoke(smoke, new Solution("Wine", 5), 10f, 4);
        });

        await pair.RunSeconds(1.25f);
        await server.WaitAssertion(() =>
        {
            var plants = new List<Vector2i>();
            var clouds = new List<Vector2i>();
            var query = server.EntMan.EntityQueryEnumerator<KudzuComponent, TransformComponent>();
            while (query.MoveNext(out _, out _, out var transform))
            {
                if (transform.GridUid == map.Grid.Owner)
                    plants.Add(tiles.TileIndicesFor(map.Grid, transform.Coordinates));
            }

            var cloudQuery = server.EntMan.EntityQueryEnumerator<SmokeComponent, TransformComponent>();
            while (cloudQuery.MoveNext(out var uid, out var cloud, out var transform))
            {
                if (transform.GridUid != map.Grid.Owner)
                    continue;

                clouds.Add(tiles.TileIndicesFor(map.Grid, transform.Coordinates));
                Assert.That(cloud.SpreadAmount, Is.EqualTo(uid == smoke ? 0 : 2));
            }
            Assert.That(plants, Is.EquivalentTo(new[] { Vector2i.Zero, middle }));
            Assert.That(clouds, Is.EquivalentTo(new[] { Vector2i.Zero, middle, end }));
            Assert.That(server.EntMan.HasComponent<ActiveEdgeSpreaderComponent>(smoke), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EvaporationTicksOncePerPrototypeAndPreservesResidue()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var tiles = server.System<SharedMapSystem>();
        var puddles = server.System<PuddleSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        Solution pure = default;
        Solution mixed = default;
        await server.WaitAssertion(() =>
        {
            var next = new Vector2i(1, 0);
            tiles.SetTile(map.Grid, next, map.Tile.Tile);
            var water = new Solution("Water", 10);
            var mixture = new Solution("Water", 5);
            mixture.AddReagent(new ReagentId("Water", [new DnaData { DNA = "sample" }]), 5);
            Assert.That(puddles.CanFullyEvaporate(mixture));
            mixture.AddReagent("Wine", 5);
            Assert.That(puddles.CanFullyEvaporate(mixture), Is.False);
            Assert.That(puddles.TrySpillAt(map.Tile, water, out var first, false));
            Assert.That(puddles.TrySpillAt(tiles.GetTileRef(map.Grid, next), mixture, out var second, false));
            Assert.That(solutions.TryGetSolution(first, "puddle", out _, out pure));
            Assert.That(solutions.TryGetSolution(second, "puddle", out _, out mixed));
        });
        await pair.RunSeconds(1.25f);
        await server.WaitAssertion(() =>
        {
            var water = pure.Contents.Single().Reagent.Prototype;
            var speed = server.ResolveDependency<IPrototypeManager>().Index<ReagentPrototype>(water).EvaporationSpeed;
            Assert.That(pure.Volume, Is.EqualTo(10 - speed));
            Assert.That(mixed.GetTotalPrototypeQuantity("Water"), Is.EqualTo(pure.Volume));
            Assert.That(mixed.GetTotalPrototypeQuantity("Wine"), Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(mixed.Contents, Has.Count.EqualTo(3));
        });
        await pair.CleanReturnAsync();
    }

    public sealed class Attempts : EntitySystem
    {
        public EntityUid Target;
        public List<ReactionPrototype> Seen = [];

        public override void Initialize()
        {
            SubscribeLocalEvent<PuddleComponent, SolutionRelayEvent<ReactionAttemptEvent>>(OnAttempt);
        }

        private void OnAttempt(Entity<PuddleComponent> ent, ref SolutionRelayEvent<ReactionAttemptEvent> args)
        {
            if (ent.Owner != Target)
                return;

            Seen.Add(args.Event.Reaction);
            args.Event.Cancelled = true;
        }
    }

    [Test]
    public async Task MultipleReactantsAndNewProductsExpandOnlyTheCurrentReactionSet()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var attempts = server.System<Attempts>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        await server.WaitAssertion(() =>
        {
            var uid = server.EntMan.SpawnAttachedTo("Puddle", map.GridCoords);
            Assert.That(solutions.TryGetSolution(uid, "puddle", out var child, out var solution));
            var mixer = server.EntMan.AddComponent<ReactionMixerComponent>(uid);
            mixer.ReactionTypes = ["Electrolysis"];
            solution.AddReagent("Water", 9);
            solutions.SetTemperature(child.Value, 350f);
            attempts.Target = uid;
            attempts.Seen.Clear();
            solutions.UpdateChemicals(child.Value, true, mixer);
            var waterAttempts = attempts.Seen.ToArray();
            Assert.That(waterAttempts.Select(r => r.ID), Does.Contain("WaterBreakdown"));

            attempts.Target = default;
            solutions.UpdateChemicals(child.Value, true, mixer);
            Assert.That(solution.GetTotalPrototypeQuantity("Hydroxide"), Is.EqualTo(FixedPoint2.New(6)));
            Assert.That(solution.GetTotalPrototypeQuantity("Hydrogen"), Is.EqualTo(FixedPoint2.New(3)));
            Assert.That(solution.Contents, Has.Count.EqualTo(2));

            solution.RemoveAllSolution();
            solution.AddReagent("Hydrogen", 3);
            solution.AddReagent("Oxygen", 3);
            attempts.Target = uid;
            attempts.Seen.Clear();
            solutions.UpdateChemicals(child.Value);
            Assert.That(attempts.Seen.Select(r => r.ID), Does.Contain("Ammonia").And.Contain("Hydroxide"));
            Assert.That(attempts.Seen, Is.EqualTo(attempts.Seen.Distinct().Order().ToArray()));
            attempts.Target = default;
            solutions.UpdateChemicals(child.Value);
            Assert.That(solution.GetTotalPrototypeQuantity("Hydroxide"), Is.EqualTo(FixedPoint2.New(6)));

            solution.RemoveAllSolution();
            solution.AddReagent("Water", 9);
            solutions.SetTemperature(child.Value, 350f);
            attempts.Target = uid;
            attempts.Seen.Clear();
            solutions.UpdateChemicals(child.Value, true, mixer);
            Assert.That(attempts.Seen, Is.EqualTo(waterAttempts));
            attempts.Target = default;
            attempts.Seen.Clear();
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CachedReactionsKeepAttemptOrderAndRespectCancellation()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var attempts = server.System<Attempts>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        await server.WaitAssertion(() =>
        {
            var uid = server.EntMan.SpawnAttachedTo("Puddle", map.GridCoords);
            Assert.That(solutions.TryGetSolution(uid, "puddle", out var child, out var solution));
            attempts.Target = uid;
            attempts.Seen.Clear();
            solution.AddReagent("Water", 5);
            solution.AddReagent(new ReagentId("Water", [new DnaData { DNA = "sample" }]), 5);
            solutions.UpdateChemicals(child.Value);
            Assert.That(attempts.Seen.Count, Is.GreaterThan(1));
            Assert.That(attempts.Seen, Is.EqualTo(attempts.Seen.Distinct().Order().ToArray()));

            solution.RemoveAllSolution();
            solution.AddReagent("Egg", 10);
            solutions.SetTemperature(child.Value, 350f);
            Assert.That(attempts.Seen.Select(r => r.ID), Does.Contain("EggCooking"));
            Assert.That(solution.GetTotalPrototypeQuantity("Egg"), Is.EqualTo(FixedPoint2.New(10)));
            attempts.Target = default;
            attempts.Seen.Clear();
            solutions.UpdateChemicals(child.Value);
            Assert.That(solution.GetTotalPrototypeQuantity("EggCooked"), Is.EqualTo(FixedPoint2.New(10)));
        });
        await pair.CleanReturnAsync();
    }
}
