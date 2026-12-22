using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Content.Server.Parallax;
using Content.Server._Mono.Planets;
using Content.Shared.Damage;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Utility;
using Robust.Shared.Serialization.Markdown;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using YamlDotNet.Core;
using Robust.Shared.Serialization;
using YamlDotNet.RepresentationModel;

namespace Content.IntegrationTests.Tests;

[TestFixture]
public sealed class PlanetSaveSafetyTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: biomeTemplate
  id: SaveSafetyForest
  layers:
  - !type:BiomeTileLayer
    tile: FloorGrass
    threshold: -1
  - !type:BiomeEntityLayer
    allowedTiles: [FloorGrass]
    entities: [FloraTree]
    threshold: -1
- type: biomeTemplate
  id: SaveSafetyRocks
  layers:
  - !type:BiomeTileLayer
    tile: FloorGrass
    threshold: -1
  - !type:BiomeEntityLayer
    allowedTiles: [FloorGrass]
    entities: [AsteroidRock]
    threshold: -1
";

    [Test]
    public async Task QueuedGenerationHonorsExistingTiles()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var session = server.PlayerMan.GetSessionById(pair.Client.Session!.UserId);
        BiomeComponent biome = default!;
        var complete = false;
        var expected = new Dictionary<Vector2i, Tile>();
        await server.WaitAssertion(() =>
        {
            entities.DeleteEntity(map.Grid);
            var grid = new MapGridComponent { NetSyncEnabled = false };
            entities.AddComponent(map.MapUid, grid);
            var system = server.System<BiomeSystem>();
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            biome = entities.AddComponent<BiomeComponent>(map.MapUid);
            system.SetSeed(map.MapUid, biome, 42);
            system.SetTemplate(map.MapUid, biome, prototypes.Index<BiomeTemplatePrototype>("SaveSafetyForest"));
            var terrain = server.System<SharedMapSystem>();
            terrain.SetTile(map.MapUid, grid, Vector2i.Zero, map.Tile.Tile);
            var viewer = entities.SpawnEntity(null, new EntityCoordinates(map.MapUid, 0.5f, 0.5f));
            server.PlayerMan.SetAttachedEntity(session, viewer);
        });

        for (var i = 0; i < 100 && !complete; i++)
        {
            await pair.RunTicksSync(3);
            await server.WaitPost(() => complete = server.System<BiomeSystem>().HasRecordedTile(biome, Vector2i.One));
        }
        await server.WaitAssertion(() =>
        {
            Assert.That(complete);
            var grid = entities.GetComponent<MapGridComponent>(map.MapUid);
            var tile = server.System<SharedMapSystem>().GetTileRef(map.MapUid, grid, Vector2i.Zero);
            Assert.That(tile.Tile, Is.EqualTo(map.Tile.Tile));
            var forest = biome.LoadedEntities[Vector2i.Zero];
            Assert.That(forest.Count, Is.EqualTo(63));
            var chunk = biome.Ground![Vector2i.Zero];
            Assert.That(chunk.Natural, Is.EqualTo(ulong.MaxValue - 1));
            Assert.That(chunk.Overrides, Has.Count.EqualTo(1));
            foreach (var index in forest.Values.Append(Vector2i.Zero))
                expected[index] = server.System<SharedMapSystem>().GetTileRef(map.MapUid, grid, index).Tile;
            Assert.That(expected.Values.All(t => t.Flags == 0));
            Assert.That(expected.Values.Any(t => t.Variant != 0));
        });
        await pair.RunTicksSync(6);
        await pair.Client.WaitAssertion(() =>
        {
            var maps = pair.Client.System<SharedMapSystem>();
            var uid = maps.GetMap(map.MapId);
            var grid = pair.Client.EntMan.GetComponent<MapGridComponent>(uid);
            foreach (var (index, tile) in expected)
                Assert.That(maps.GetTileRef(uid, grid, index).Tile, Is.EqualTo(tile));
        });
        await server.WaitPost(() =>
        {
            server.PlayerMan.SetAttachedEntity(session, null);
            entities.DeleteEntity(map.MapUid);
        });
        await pair.RunTicksSync(5);
        await pair.CleanReturnAsync();
    }

    [TestCase("SaveSafetyForest")]
    [TestCase("SaveSafetyRocks")]
    public async Task UnloadRetainsPlayerChanges(string template)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var testMap = await pair.CreateTestMap();
        Entity<MapGridComponent> grid = default;
        BiomeComponent biome = default!;
        KeyValuePair<EntityUid, Vector2i>[] trees = [];
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var biomes = server.System<BiomeSystem>();
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            grid = maps.CreateGridEntity(testMap.MapId);
            biome = entities.AddComponent<BiomeComponent>(grid);
            biomes.SetSeed(grid, biome, 42);
            biomes.SetTemplate(grid, biome, prototypes.Index<BiomeTemplatePrototype>(template));
            using var loading = Load();
            Assert.That(loading.MoveNext());
            Assert.That(biome.LoadedChunks, Does.Not.Contain(Vector2i.Zero));
            while (loading.MoveNext()) { }
            Assert.That(biome.LoadedChunks, Does.Contain(Vector2i.Zero));
            trees = biome.LoadedEntities[Vector2i.Zero].ToArray();
            Assert.That(trees.Length, Is.GreaterThan(4));
        });
        await server.WaitRunTicks(60);
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            Assert.That(Invoke("IsPristine", trees[0].Key, biome), Is.True);
            using (var interrupted = Steps("UnloadChunk", biome, grid.Owner, grid.Comp, Vector2i.Zero))
            {
                Assert.That(interrupted.MoveNext());
                Assert.That(interrupted.MoveNext());
                Assert.That(entities.Deleted(trees[0].Key));
            }
            using (var resumed = Load())
                while (resumed.MoveNext()) { }
            var regenerated = biome.LoadedEntities[Vector2i.Zero];
            Assert.That(regenerated.Count, Is.EqualTo(trees.Length));
            Assert.That(regenerated.Values.Distinct().Count(), Is.EqualTo(trees.Length));
            Assert.That(biome.UnloadQueue.Count, Is.EqualTo(1));
            entities.DeleteEntity(regenerated.Single(pair => pair.Value == trees[0].Value).Key);
            server.System<DamageableSystem>().TryChangeDamage(trees[1].Key,
                new DamageSpecifier(prototypes.Index<DamageTypePrototype>("Blunt"), 5), ignoreResistances: true);
            var persistence = server.System<PlanetPersistenceSystem>();
            var saved = persistence.SerializeEntityTree(prototypes.Index<PlanetTypePrototype>("PlanetAsclepiu"),
                trees[1].Key, _ => false);
            using var text = new StringWriter();
            new YamlStream(new YamlDocument(saved.Write().ToYamlNode())).Save(new YamlMappingFix(new Emitter(text)), assignAnchors: false);
            Assert.That(server.System<MapLoaderSystem>().TryLoadEntity(new StringReader(text.ToString()), "damage check", out var restored));
            Assert.That(entities.GetComponent<DamageableComponent>(restored!.Value).TotalDamage,
                Is.EqualTo(entities.GetComponent<DamageableComponent>(trees[1].Key).TotalDamage));
            entities.DeleteEntity(restored.Value);
            entities.DeleteEntity(trees[2].Key);
            var wall = entities.SpawnEntity("WallSolid", maps.GridTileToLocal(grid, grid.Comp, trees[2].Value));
            using var unloading = Steps("UnloadChunk", biome, grid.Owner, grid.Comp, Vector2i.Zero);
            Assert.That(unloading.MoveNext());
            Assert.That(biome.LoadedChunks, Does.Not.Contain(Vector2i.Zero));
            Assert.That(entities.EntityExists(trees[4].Key));
            var item = entities.SpawnEntity("Crowbar", maps.GridTileToLocal(grid, grid.Comp, trees[3].Value));
            while (unloading.MoveNext()) { }
            Assert.That(entities.EntityExists(trees[1].Key));
            Assert.That(entities.EntityExists(wall));
            Assert.That(entities.EntityExists(item));
            Assert.That(entities.Deleted(trees[4].Key));
            Assert.That(biome.ModifiedTiles[Vector2i.Zero], Is.SupersetOf(trees.Take(4).Select(t => t.Value)));
            using var reloading = Load();
            while (reloading.MoveNext()) { }
            Assert.That(biome.LoadedEntities[Vector2i.Zero].Values, Does.Not.Contain(trees[0].Value));
            Assert.That(entities.EntityExists(trees[1].Key));

        });
        await pair.CleanReturnAsync();

        IEnumerator<object?> Load()
        {
            var sampler = server.System<BiomeSystem>().GetSampler(biome, grid);
            var cells = BiomeSystem.GenerateChunk(sampler, Vector2i.Zero, populate: true);
            Invoke("PlaceGround", biome, grid.Owner, grid.Comp, Vector2i.Zero, cells.Tiles);
            return Steps("PopulateChunk", biome, grid.Owner, grid.Comp, Vector2i.Zero, cells);
        }

        IEnumerator<object?> Steps(string name, params object[] args) =>
            ((IEnumerable<object?>) Invoke(name, args)).GetEnumerator();

        object Invoke(string name, params object[] args) => typeof(BiomeSystem)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(server.System<BiomeSystem>(), args)!;
    }

    [Test]
    public void DeletedRoundCannotBeRecoveredFromStaleBackup()
    {
        var data = new VirtualWritableDirProvider();
        var round = new ResPath("/persistence/test/20261212T1948445559829Z-2659");
        var backup = round.WithName(round.Filename + ".previous");
        data.CreateDir(round);
        data.CreateDir(backup);
        PlanetPersistenceSystem.DeletePublishedFolder(data, round);
        Assert.That(data.Exists(round) || data.Exists(backup), Is.False);
    }

    [Test]
    public async Task DetachedWriterReplacesCompleteFiles()
    {
        var temp = Directory.CreateTempSubdirectory("planet-save-");
        var directory = Path.Join(temp.FullName, "round");
        void Write(string value) => PlanetPersistenceSystem.WriteSnapshot(directory,
            new MappingDataNode { { "value", value } }, new MappingDataNode { { "seed", "42" } });

        try
        {
            await Task.Run(() => Write("old"));
            await Task.Run(() => Write("new"));
            var yaml = new YamlStream();
            using (var file = File.OpenText(Path.Combine(directory, "map", "stack.yml")))
                yaml.Load(file);
            Assert.That(((YamlMappingNode) yaml.Documents[0].RootNode).Children[new YamlScalarNode("value")].ToString(), Is.EqualTo("new"));
            Assert.That(Directory.Exists(directory + ".previous"), Is.False);
            Assert.That(Directory.Exists(directory + ".pending"), Is.False);

            Directory.Move(directory, directory + ".previous");
            File.WriteAllText(directory + ".pending", "blocked");
            Assert.Throws<IOException>(() => Write("broken"));
            Assert.That(File.ReadAllText(Path.Combine(directory, "map", "stack.yml")), Does.Contain("new"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
