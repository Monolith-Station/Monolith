using System.Numerics;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono;
using Content.Shared._Mono.Hangars;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.Physics;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class ShuttleImpactTest
{
    public sealed class ImpactEvents : EntitySystem
    {
        public EntityUid Wall;
        public EntityUid Grid;
        public int Hits;
        public int RemovedTogether;

        public override void Initialize()
        {
            SubscribeLocalEvent<DamageableComponent, DamageChangedEvent>(OnDamage);
            SubscribeLocalEvent<TileChangedEvent>(OnTiles);
        }

        private void OnDamage(EntityUid uid, DamageableComponent component, DamageChangedEvent args)
        {
            if (uid == Wall && args.DamageIncreased)
                Hits++;
        }

        private void OnTiles(ref TileChangedEvent args)
        {
            if (args.Entity.Owner != Grid || RemovedTogether != 0)
                return;

            foreach (var change in args.Changes)
            {
                if (change.NewTile.IsEmpty)
                    RemovedTogether++;
            }
        }
    }

    [TestCase(90f, -0.02f)]
    [TestCase(-90f, -0.02f)]
    [TestCase(90f, 0.25f)]
    public async Task OnlyClosingHullFacesTakeDamage(float speed, float gap)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var physics = server.System<SharedPhysicsSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var maps = server.System<SharedMapSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();

        await server.WaitAssertion(() =>
        {
            var ship = maps.CreateGridEntity(map.MapId);
            var station = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(ship, new Vector2(50, 50));
            transforms.SetLocalPosition(station, new Vector2(62f + gap, 50));
            var plating = new Tile(tiles["Plating"].TileId);
            for (var x = 0; x < 12; x++)
                maps.SetTile(ship, new Vector2i(x, 0), plating);
            maps.SetTile(station, Vector2i.Zero, plating);
            maps.SetTile(station, new Vector2i(1, 0), plating);
            physics.SetBodyType(station, BodyType.Static);

            EntityUid Wall(EntityUid grid, int x) => em.SpawnAttachedTo("WallSolid", new EntityCoordinates(grid, x + 0.5f, 0.5f));
            var bow = Wall(ship, 11);
            var shipInterior = Wall(ship, 10);
            var hull = Wall(station, 0);
            var stationInterior = Wall(station, 1);
            var events = server.System<ImpactEvents>();
            events.Wall = hull;
            events.Hits = 0;
            physics.SetLinearVelocity(ship, new Vector2(speed, 0));
            physics.Update(1f / 60);
            float Damage(EntityUid uid) => em.GetComponent<DamageableComponent>(uid).TotalDamage.Float();
            var bowDamage = Damage(bow);
            var hullDamage = Damage(hull);
            Assert.That(events.Hits, Is.EqualTo(speed > 0 ? 1 : 0));
            Assert.That(bowDamage > 0, Is.EqualTo(speed > 0), "bow on first solve");
            Assert.That(hullDamage > 0, Is.EqualTo(speed > 0), "hull on first solve");
            if (gap > 0)
                Assert.That(em.GetComponent<TransformComponent>(ship).LocalPosition.X, Is.LessThan(50f + gap + 0.05f));

            physics.Update(1f / 60);
            Assert.That(Damage(bow), Is.EqualTo(bowDamage));
            Assert.That(Damage(hull), Is.EqualTo(hullDamage));
            Assert.That(Damage(shipInterior), Is.Zero);
            Assert.That(Damage(stationInterior), Is.Zero);
            Assert.That(maps.GetTileRef(station, Vector2i.Zero).Tile.IsEmpty, Is.False);
            Assert.That(em.GetComponent<PhysicsComponent>(station).LinearVelocity, Is.EqualTo(Vector2.Zero));

            if (gap <= 0)
                return;

            transforms.SetLocalPosition(ship, new Vector2(45, 50));
            physics.SetLinearVelocity(ship, Vector2.Zero);
            physics.SetAngularVelocity(ship, 0);
            physics.Update(1f / 60);
            transforms.SetLocalRotation(ship, Angle.Zero);
            transforms.SetLocalPosition(ship, new Vector2(50, 50));
            physics.SetLinearVelocity(ship, new Vector2(speed, 0));
            physics.Update(1f / 60);
            Assert.That(events.Hits, Is.EqualTo(2), "new contact in a later solve of the same tick");
        });

        await pair.CleanReturnAsync();
    }

    [TestCase(0f, false)]
    [TestCase(4f, true)]
    public async Task UraniumBrickPunchesThroughArmoredHullAtFullSpeed(float radius, bool expectBreach)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var physics = server.System<SharedPhysicsSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var maps = server.System<SharedMapSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();

        await server.WaitAssertion(() =>
        {
            var ship = maps.CreateGridEntity(map.MapId);
            var target = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(ship, new Vector2(50, 50));
            transforms.SetLocalPosition(target, new Vector2(57, 50));
            var plating = new Tile(tiles["Plating"].TileId);

            EntityUid Wall(Entity<MapGridComponent> grid, int x, int y, string prototype)
            {
                maps.SetTile(grid, new Vector2i(x, y), plating);
                return em.SpawnAttachedTo(prototype, new EntityCoordinates(grid.Owner, x + 0.5f, y + 0.5f));
            }

            for (var x = 0; x < 4; x++)
            for (var y = 0; y < 2; y++)
                Wall(ship, x, y, "WallUranium");

            var hull = Wall(target, 0, 0, "WallPlastitanium");
            var otherHull = Wall(target, 0, 1, "WallPlastitanium");
            var interior = Wall(target, 1, 0, "WallPlastitanium");
            Wall(target, 1, 1, "WallPlastitanium");
            for (var x = 2; x < 5; x++)
                maps.SetTile(target, new Vector2i(x, 0), plating);
            var distantHull = Wall(target, 5, 0, "WallPlastitanium");
            physics.SetBodyType(target, BodyType.Static);

            var maxSpeed = server.CfgMan.GetCVar(Robust.Shared.CVars.MaxLinVelocity);
            var impactRadius = server.CfgMan.GetCVar(CCVars.ImpactRadius);
            try
            {
                server.CfgMan.SetCVar(Robust.Shared.CVars.MaxLinVelocity, 500f);
                server.CfgMan.SetCVar(CCVars.ImpactRadius, radius);
                physics.SetLinearVelocity(ship, new Vector2(500f, 0));
                physics.Update(1f / 60);
                float Damage(EntityUid uid) => em.TryGetComponent<DamageableComponent>(uid, out var damageable)
                    ? damageable.TotalDamage.Float()
                    : 0f;
                bool Destroyed(EntityUid uid) => !em.EntityExists(uid) || em.IsQueuedForDeletion(uid);
                Assert.That(Destroyed(hull) || Destroyed(otherHull), Is.EqualTo(expectBreach),
                    $"outer wall damage: {Damage(hull)}, {Damage(otherHull)}");
                Assert.That(Destroyed(interior), Is.EqualTo(expectBreach), $"inner wall damage: {Damage(interior)}");
                Assert.That(em.GetComponent<DamageableComponent>(distantHull).TotalDamage.Float(), Is.Zero);
            }
            finally
            {
                server.CfgMan.SetCVar(Robust.Shared.CVars.MaxLinVelocity, maxSpeed);
                server.CfgMan.SetCVar(CCVars.ImpactRadius, impactRadius);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BothEndsBreakBeforeGridSplits()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var physics = server.System<SharedPhysicsSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var maps = server.System<SharedMapSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();
        var events = server.System<ImpactEvents>();

        await server.WaitAssertion(() =>
        {
            var ship = maps.CreateGridEntity(map.MapId);
            var station = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(ship, new Vector2(50, 50));
            transforms.SetLocalPosition(station, new Vector2(61.98f, 50));
            var plating = new Tile(tiles["Plating"].TileId);
            for (var x = 0; x < 12; x++)
            for (var y = 0; y < 3; y++)
                maps.SetTile(ship, new Vector2i(x, y), plating);
            for (var y = -1; y <= 3; y++)
                maps.SetTile(station, new Vector2i(0, y), plating);
            physics.SetBodyType(station, BodyType.Static);
            events.Grid = station;
            events.RemovedTogether = 0;
            var threshold = server.CfgMan.GetCVar(CCVars.TileBreakEnergyMultiplier);
            try
            {
                server.CfgMan.SetCVar(CCVars.TileBreakEnergyMultiplier, 1f);
                physics.SetLinearVelocity(ship, new Vector2(90, 0));
                physics.Update(1f / 60);
                Assert.That(events.RemovedTogether, Is.EqualTo(2));
            }
            finally
            {
                server.CfgMan.SetCVar(CCVars.TileBreakEnergyMultiplier, threshold);
            }
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("front")]
    [TestCase("back")]
    [TestCase("docked")]
    [TestCase("godmode")]
    [TestCase("shielded")]
    [TestCase("hangar-front")]
    [TestCase("hangar-back")]
    public async Task OnlyHardFixturesAtTheImpactFaceProtectTheFloor(string scenario)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var physics = server.System<SharedPhysicsSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var maps = server.System<SharedMapSystem>();
        var fixtures = server.System<FixtureSystem>();
        var docking = server.System<DockingSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();

        await server.WaitAssertion(() =>
        {
            var ship = maps.CreateGridEntity(map.MapId);
            var station = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(ship, new Vector2(50, 50));
            transforms.SetLocalPosition(station, new Vector2(61.98f, 50));
            var plating = new Tile(tiles["Plating"].TileId);
            for (var x = 0; x < 12; x++)
                maps.SetTile(ship, new Vector2i(x, 0), plating);
            var deck = scenario is "hangar-front" or "hangar-back";
            maps.SetTile(station, Vector2i.Zero, deck ? new Tile(tiles[HangarDeckSystem.DeckTileId].TileId) : plating);
            maps.SetTile(station, new Vector2i(1, 0), plating);
            physics.SetBodyType(station, BodyType.Static);

            var bow = em.SpawnAttachedTo("WallSolid", new EntityCoordinates(ship, 11.5f, 0.5f));
            var door = em.SpawnAttachedTo("Windoor", new EntityCoordinates(station, 0.5f, 0.5f));
            transforms.SetLocalRotation(door, Angle.FromDegrees(scenario is "back" or "hangar-back" ? 90 : -90));
            Assert.That(fixtures.TryCreateFixture(door, new PhysShapeCircle(1f), "sensor", density: 10000,
                hard: false, collisionLayer: (int) CollisionGroup.WallLayer), Is.True);
            if (scenario == "godmode")
                em.EnsureComponent<GridGodModeComponent>(station);
            if (scenario == "shielded")
            {
                em.EnsureComponent<ShipShieldEmitterComponent>(bow).CollisionResistanceMultiplier = 0f;
                em.EnsureComponent<ShipShieldedComponent>(ship).Source = bow;
            }
            if (scenario == "docked")
            {
                var portA = em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(ship, 10.5f, 0.5f));
                var portB = em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(station, 1.5f, 0.5f));
                var dockA = em.GetComponent<DockingComponent>(portA);
                var dockB = em.GetComponent<DockingComponent>(portB);
                dockA.DockJointId = dockB.DockJointId = "custom-port";
                docking.Dock((portA, dockA), (portB, dockB));
                Assert.That(docking.AreGridsDocked(ship, station), Is.True);
            }

            var threshold = server.CfgMan.GetCVar(CCVars.TileBreakEnergyMultiplier);
            var doorDamage = em.GetComponent<DamageableComponent>(door);
            try
            {
                server.CfgMan.SetCVar(CCVars.TileBreakEnergyMultiplier, 1f);
                physics.SetLinearVelocity(ship, new Vector2(90f, 0));
                physics.Update(1f / 60);
            }
            finally
            {
                server.CfgMan.SetCVar(CCVars.TileBreakEnergyMultiplier, threshold);
            }

            Assert.That(doorDamage.TotalDamage.Float() > 0, Is.EqualTo(scenario is "front" or "hangar-front"), "windoor");
            Assert.That(em.GetComponent<DamageableComponent>(bow).TotalDamage.Float() > 0,
                Is.EqualTo(scenario is "front" or "back" or "hangar-front"), "bow");
            Assert.That(maps.GetTileRef(station, Vector2i.Zero).Tile.IsEmpty, Is.EqualTo(scenario == "back"), "floor");
        });

        await pair.CleanReturnAsync();
    }
}
