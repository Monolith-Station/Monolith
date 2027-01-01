using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Client._Mono.Weapons.Ranged.Systems;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.FireControl;
using Content.Server.Movement.Components;
using Content.Shared._CE.ZLevels.Core.Events;
using Content.Shared._Mono.ShipGuns;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._RMC14.CCVar;
using Content.Shared._RMC14.Weapons.Ranged.Prediction;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Client.GameObjects;
using Robust.Shared;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class GunPredictionCoverageTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task Configure(bool prediction, int rate = 10)
    {
        await Server.WaitPost(() =>
        {
            Server.CfgMan.SetCVar(CVars.NetTickrate, rate);
            Server.CfgMan.SetCVar(RMCCVars.RMCGunPrediction, prediction);
            Server.CfgMan.SetCVar(RMCCVars.RMCGunPredictionPreventCollision, true);
        });
        await Client.WaitPost(() =>
        {
            Client.CfgMan.SetCVar(CVars.NetBufferSize, 2);
            Client.CfgMan.SetCVar(CVars.NetPredictLagBias, 0.15f);
        });
        await RunTicks(12);
        Assert.That(STiming.TickRate, Is.EqualTo(rate));
        Assert.That(CTiming.TickRate, Is.EqualTo(rate));
        Assert.That(Server.System<SharedGunSystem>().GunPrediction, Is.EqualTo(prediction));
        Assert.That(Client.System<SharedGunSystem>().GunPrediction, Is.EqualTo(prediction));
    }

    private static List<EntityUid> Shots(IEntityManager entities, EntityUid weapon)
    {
        var shots = new List<EntityUid>();
        var query = entities.EntityQueryEnumerator<ProjectileComponent>();
        while (query.MoveNext(out var uid, out var projectile))
        {
            if (projectile.Weapon == weapon)
                shots.Add(uid);
        }
        return shots;
    }

    [TestCase("WeaponPistolViper", 10, false, true, 1)]
    [TestCase("WeaponPistolViper", 10, true, true, 1)]
    [TestCase("WeaponPistolViper", 10, true, false, 0)]
    [TestCase("WeaponRifleLecter", 10, true, true, 4)]
    [TestCase("WeaponRifleLecter", 20, true, true, 4)]
    public async Task HandheldShots(string prototype, int rate, bool prediction, bool closeBolt, int expected)
    {
        await Configure(prediction, rate);
        var netGun = await PlaceInHands(prototype);
        var gun = SEntMan.GetEntity(netGun);
        await Server.WaitAssertion(() =>
        {
            Server.System<SharedCombatModeSystem>().SetInCombatMode(SPlayer, true);
            var magazine = SEntMan.GetComponent<ChamberMagazineAmmoProviderComponent>(gun);
            Server.System<SharedGunSystem>().SetBoltClosed(gun, magazine, closeBolt, SPlayer);
            Assert.That(magazine.BoltClosed, Is.EqualTo(closeBolt));
        });
        await RunTicks(18);

        var clientGun = CEntMan.GetEntity(netGun);
        var visuals = Client.System<InfantryShotVisualsSystem>();
        var interval = (int) Math.Ceiling(rate / SEntMan.GetComponent<GunComponent>(gun).FireRateModified);
        var serverShots = new HashSet<NetEntity>();
        var replicas = new HashSet<NetEntity>();
        var requests = Math.Max(expected, 1);
        for (var step = 0; step < interval * requests + rate + 12; step++)
        {
            await Client.WaitAssertion(() =>
            {
                if (step % interval == 0 && step / interval < requests)
                {
                    var count = visuals.PredictedTracerCount + (prediction && closeBolt ? 1 : 0);
                    CEntMan.RaisePredictiveEvent(new RequestShootEvent { Gun = netGun, Coordinates = new NetCoordinates(Player, 10f, 0f) });
                    Assert.That(visuals.PredictedTracerCount, Is.EqualTo(count));
                    visuals.FrameUpdate(1f / 120f);
                    Assert.That(visuals.PredictedTracerCount, Is.EqualTo(count));
                }
                foreach (var uid in Shots(CEntMan, clientGun))
                {
                    Assert.That(CEntMan.IsClientSide(uid), Is.False);
                    if (!replicas.Add(CEntMan.GetNetEntity(uid)))
                        continue;
                    Assert.That(CEntMan.HasComponent<InfantryShotVisualsComponent>(uid));
                    if (!prediction)
                        Assert.That(CEntMan.GetComponent<SpriteComponent>(uid).Visible, Is.True);
                }
                visuals.FrameUpdate(TickPeriod);
            });
            await RunTicks(1);
            foreach (var uid in Shots(SEntMan, gun))
            {
                if (!serverShots.Add(SEntMan.GetNetEntity(uid)))
                    continue;
                Assert.That(SEntMan.GetComponent<ProjectileComponent>(uid).Shooter, Is.EqualTo(SPlayer));
                Assert.That(SEntMan.GetComponent<PhysicsComponent>(uid).LinearVelocity.Length(), Is.Positive);
                Assert.That(SEntMan.HasComponent<PredictedProjectileServerComponent>(uid), Is.False);
            }
        }
        Assert.That(visuals.PredictedTracerCount, Is.Zero);
        Assert.That(serverShots, Has.Count.EqualTo(expected));
        Assert.That(replicas, Is.EquivalentTo(serverShots));
        if (!closeBolt)
            return;

        var chamber = (ContainerSlot) Server.System<SharedContainerSystem>().GetContainer(gun, "gun_chamber");
        var clientChamber = (ContainerSlot) Client.System<SharedContainerSystem>().GetContainer(clientGun, "gun_chamber");
        Assert.That(chamber.ContainedEntity, Is.Not.Null);
        Assert.That(clientChamber.ContainedEntity, Is.Not.Null);
        Assert.That(CEntMan.GetNetEntity(clientChamber.ContainedEntity!.Value),
            Is.EqualTo(SEntMan.GetNetEntity(chamber.ContainedEntity!.Value)));
    }

    [TestCase("WeaponPistolViper", 1)]
    [TestCase("WeaponShotgunSawn", 6)]
    [TestCase("WeaponLaserGun", 0)]
    public async Task PressAndReleaseBetweenTicks(string prototype, int pellets)
    {
        await Configure(true, 30);
        var gun = await PlaceInHands(prototype);
        await Server.WaitPost(() =>
        {
            for (var x = 1; x <= 16; x++)
                MapSystem.SetTile(MapData.Grid, new Vector2i(x, 0), MapData.Tile.Tile);
            Server.System<SharedCombatModeSystem>().SetInCombatMode(SPlayer, true);
            var weapon = SEntMan.GetEntity(gun);
            if (SEntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(weapon, out var magazine))
                Server.System<SharedGunSystem>().SetBoltClosed(weapon, magazine, true, SPlayer);
        });
        await RunTicks(30);

        var visuals = Client.System<InfantryShotVisualsSystem>();
        var transform = Client.System<SharedTransformSystem>();
        var clientGun = CEntMan.GetEntity(gun);
        var serverGun = SEntMan.GetEntity(gun);
        var aim = new NetCoordinates(Player, 10f, 0f);
        var predicted = new List<Vector2>();
        var beams = 0;
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Down, aim);
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Up, aim);
        Assert.That(Shots(SEntMan, serverGun), Is.Empty);
        await Client.WaitAssertion(() =>
        {
            Assert.That(visuals.PredictedTracerCount, Is.EqualTo(pellets));
            Assert.That(CEntMan.GetComponent<GunComponent>(clientGun).NextFire, Is.GreaterThan(CTiming.CurTime));
            var start = transform.GetWorldPosition(CPlayer);
            for (var i = 0; i < 18; i++)
                visuals.FrameUpdate(1f / 120f);
            var sprites = CEntMan.EntityQueryEnumerator<SpriteComponent, MetaDataComponent>();
            while (sprites.MoveNext(out var uid, out var sprite, out var meta))
            {
                if (!CEntMan.IsClientSide(uid) || !sprite.Visible)
                    continue;
                if (meta.EntityPrototype?.ID == "HitscanEffect")
                    beams++;
                if (!CEntMan.HasComponent<InfantryShotVisualsComponent>(uid))
                    continue;
                Assert.That(CEntMan.HasComponent<ProjectileComponent>(uid), Is.False);
                Assert.That(CEntMan.HasComponent<PhysicsComponent>(uid), Is.False);
                Assert.That(sprite.LayerData.Any(layer => layer.Visible && layer.State.IsValid), Is.True);
                var motion = transform.GetWorldPosition(uid) - start;
                Assert.That(motion.X, Is.GreaterThan(3f));
                predicted.Add(motion / 0.15f);
            }
            Assert.That(predicted, Has.Count.EqualTo(pellets));
            if (pellets == 0)
                Assert.That(beams, Is.Positive);
        });

        var matched = new HashSet<NetEntity>();
        for (var tick = 0; tick < 14; tick++)
        {
            await RunTicks(1);
            await Client.WaitAssertion(() =>
            {
                foreach (var uid in Shots(CEntMan, clientGun))
                {
                    if (!matched.Add(CEntMan.GetNetEntity(uid)))
                        continue;
                    Assert.That(CEntMan.GetComponent<SpriteComponent>(uid).Visible, Is.False);
                    var velocity = CEntMan.GetComponent<PhysicsComponent>(uid).LinearVelocity;
                    Assert.That(predicted.Any(v => Vector2.Distance(v, velocity) < 0.1f), Is.True);
                }
                visuals.FrameUpdate(TickPeriod);
            });
        }
        Assert.That(matched, Has.Count.EqualTo(pellets));
        Assert.That(Shots(SEntMan, serverGun), Has.Count.EqualTo(pellets));
        Assert.That(SEntMan.GetComponent<GunComponent>(serverGun).ShotCounter, Is.Zero);
        if (pellets == 0)
        {
            var count = 0;
            var query = CEntMan.EntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out var meta))
                if (meta.EntityPrototype?.ID == "HitscanEffect")
                    count++;
            Assert.That(count, Is.EqualTo(beams));
        }
    }

    private async Task<(MapId Other, EntityUid Network, EntityUid Near, EntityUid Far)> PrepareCrossLevelRange(
        EntityUid weapon, bool up, bool opening, float wallX)
    {
        var source = MapData.Grid;
        EntityUid near = default, far = default, network = default;
        MapId other = default;
        await Server.WaitAssertion(() =>
        {
            var destination = MapSystem.CreateMap(out other, runMapInit: true);
            var target = MapSystem.CreateGridEntity(other);
            var levels = Server.System<CEZLevelsSystem>();
            var net = levels.CreateMapNetwork();
            network = net.Owner;
            Assert.That(levels.TryAddMapsIntoNetwork(net, new Dictionary<EntityUid, int>
            {
                [MapData.MapUid] = 0,
                [destination] = up ? 1 : -1,
            }));
            var upper = up ? target : source;
            foreach (var grid in new[] { source, target })
            {
                for (var x = 1; x <= 9; x++)
                {
                    MapSystem.SetTile(grid, new Vector2i(x, 1), MapData.Tile.Tile);
                    if (x != 4 || grid.Owner != upper.Owner || !opening)
                        MapSystem.SetTile(grid, new Vector2i(x, 0), MapData.Tile.Tile);
                    MapSystem.SetTile(grid, new Vector2i(x, -1), MapData.Tile.Tile);
                }
            }

            near = SEntMan.SpawnAttachedTo("WallSolid", new EntityCoordinates(source, wallX, 0.5f));
            far = SEntMan.SpawnAttachedTo("WallSolid", new EntityCoordinates(target, 8.5f, 0.5f));
            Transform.SetCoordinates(SPlayer, new EntityCoordinates(target, 1.5f, 0.5f));
            Transform.SetCoordinates(SPlayer, new EntityCoordinates(source, 0.5f, 0.5f));
            if (up)
                SEntMan.EventBus.RaiseLocalEvent(SPlayer, new CEToggleZLevelLookUpAction());
            Server.System<SharedCombatModeSystem>().SetInCombatMode(SPlayer, true);
            if (SEntMan.TryGetComponent<ChamberMagazineAmmoProviderComponent>(weapon, out var magazine))
                Server.System<SharedGunSystem>().SetBoltClosed(weapon, magazine, true, SPlayer);
        });
        await RunTicks(34);
        Assert.That(CEntMan.EntityExists(ToClient(far)), Is.True);
        return (other, network, near, far);
    }

    private async Task CheckRangeHit(EntityUid network, EntityUid near, EntityUid far, MapId other, bool crosses)
    {
        await Server.WaitAssertion(() =>
        {
            var hit = SEntMan.GetComponent<DamageableComponent>(crosses ? far : near);
            var missed = SEntMan.GetComponent<DamageableComponent>(crosses ? near : far);
            Assert.That(hit.TotalDamage.Float(), Is.Positive);
            Assert.That(missed.TotalDamage.Float(), Is.Zero);
            MapSystem.DeleteMap(other);
            SEntMan.DeleteEntity(network);
        });
    }

    [TestCase("WeaponPistolViper", true, true)]
    [TestCase("WeaponPistolViper", false, true)]
    [TestCase("WeaponPistolViper", true, false)]
    [TestCase("WeaponPistolViper", false, false)]
    [TestCase("WeaponPistolViper", false, true, true)]
    [TestCase("WeaponShotgunSawn", true, true)]
    [TestCase("WeaponShotgunSawn", false, true)]
    public async Task CrossLevelShot(string prototype, bool up, bool opening, bool wallBefore = false)
    {
        await Configure(true, 30);
        var gun = await PlaceInHands(prototype);
        var shotgun = prototype == "WeaponShotgunSawn";
        var wallX = wallBefore ? 2.5f : shotgun ? 8.5f : 5.5f;
        var (other, network, near, far) = await PrepareCrossLevelRange(ToServer(gun), up, opening, wallX);
        var visuals = Client.System<InfantryShotVisualsSystem>();
        var transform = Client.System<SharedTransformSystem>();
        var crosses = opening && !wallBefore;
        var expectedCrossings = !crosses ? 0 : shotgun ? 4 : 1;
        var aim = new NetCoordinates(Player, 4f, 0f);
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Down, aim);
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Up, aim);
        await Client.WaitAssertion(() =>
        {
            var predicted = new List<EntityUid>();
            var query = CEntMan.EntityQueryEnumerator<InfantryShotVisualsComponent, TransformComponent>();
            while (query.MoveNext(out var id, out _, out var xform))
            {
                Assert.That(CEntMan.IsClientSide(id), Is.True);
                Assert.That(xform.MapID, Is.EqualTo(MapId));
                predicted.Add(id);
            }
            Assert.That(predicted, Has.Count.EqualTo(shotgun ? 6 : 1));
            for (var i = 0; i < 18; i++)
                visuals.FrameUpdate(1f / 120f);
            Assert.That(predicted.Count(id => transform.GetMapId(id) == other), Is.EqualTo(expectedCrossings));
            foreach (var id in predicted)
            {
                Assert.That(CEntMan.GetComponent<SpriteComponent>(id).Visible, Is.EqualTo(crosses));
                if (crosses)
                    Assert.That(transform.GetWorldPosition(id).X, Is.EqualTo(6.5f).Within(0.1f));
            }
            visuals.FrameUpdate(0.06f);
            if (!shotgun)
                Assert.That(CEntMan.GetComponent<SpriteComponent>(predicted.Single()).Visible, Is.False);
        });
        Assert.That(Shots(SEntMan, ToServer(gun)), Is.Empty);

        var clientGun = ToClient(gun);
        var replicas = new HashSet<EntityUid>();
        for (var tick = 0; tick < (shotgun ? 36 : 18); tick++)
        {
            await RunTicks(1);
            await Client.WaitAssertion(() =>
            {
                visuals.FrameUpdate(TickPeriod);
                foreach (var id in Shots(CEntMan, clientGun))
                {
                    if (transform.GetMapId(id) != other || !replicas.Add(id))
                        continue;
                    Assert.That(CEntMan.GetComponent<SpriteComponent>(id).Visible, Is.False);
                }
            });
        }
        Assert.That(replicas, Has.Count.EqualTo(expectedCrossings));
        Assert.That(visuals.PredictedTracerCount, Is.Zero);
        await CheckRangeHit(network, near, far, other, crosses);
    }

    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true, true)]
    [TestCase(false, true, false, false)]
    public async Task CrossLevelBeam(bool up, bool opening, bool wallBefore = false, bool prediction = true)
    {
        await Configure(prediction, 30);
        var gun = await PlaceInHands("WeaponLaserGun");
        var (other, network, near, far) = await PrepareCrossLevelRange(ToServer(gun), up, opening, wallBefore ? 2.5f : 5.5f);
        var aim = new NetCoordinates(Player, 4f, 0f);
        var crosses = opening && !wallBefore;
        var expected = crosses ? (2, 2) : (3, 0);
        if (prediction)
        {
            await SetKey(EngineKeyFunctions.Use, BoundKeyState.Down, aim);
            await SetKey(EngineKeyFunctions.Use, BoundKeyState.Up, aim);
        }
        else
        {
            await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new RequestShootEvent { Gun = gun, Coordinates = aim }));
        }

        Assert.That(BeamCount(), Is.EqualTo(prediction ? expected : (0, 0)));
        Assert.That(SEntMan.GetComponent<DamageableComponent>(near).TotalDamage.Float(), Is.Zero);
        Assert.That(SEntMan.GetComponent<DamageableComponent>(far).TotalDamage.Float(), Is.Zero);
        await RunTicks(14);
        Assert.That(BeamCount(), Is.EqualTo(expected));
        await CheckRangeHit(network, near, far, other, crosses);

        (int Source, int Destination) BeamCount()
        {
            var local = 0;
            var remote = 0;
            var query = CEntMan.EntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID != "HitscanEffect")
                    continue;
                if (xform.MapID == other)
                    remote++;
                else if (xform.MapID == MapId)
                    local++;
            }
            return (local, remote);
        }
    }

    [Test]
    public async Task WallStopsVisualBeforeServerHit()
    {
        await Configure(true, 30);
        var gun = await PlaceInHands("WeaponPistolViper");
        var weapon = SEntMan.GetEntity(gun);
        var wall = await SpawnTarget("WallSolid");
        await Server.WaitPost(() =>
        {
            Server.System<SharedCombatModeSystem>().SetInCombatMode(SPlayer, true);
            Server.System<SharedGunSystem>().SetBoltClosed(weapon,
                SEntMan.GetComponent<ChamberMagazineAmmoProviderComponent>(weapon), true, SPlayer);
        });
        await RunTicks(30);

        var visuals = Client.System<InfantryShotVisualsSystem>();
        var aim = new NetCoordinates(Player, 10f, 0f);
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Down, aim);
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Up, aim);
        await Client.WaitAssertion(() =>
        {
            Assert.That(visuals.PredictedTracerCount, Is.EqualTo(1));
            var query = CEntMan.EntityQueryEnumerator<InfantryShotVisualsComponent, SpriteComponent>();
            Assert.That(query.MoveNext(out var uid, out _, out var sprite), Is.True);
            Assert.That(CEntMan.IsClientSide(uid), Is.True);
            Assert.That(sprite!.Visible, Is.True);
            visuals.FrameUpdate(0.15f);
            Assert.That(sprite.Visible, Is.False);
            Assert.That(CEntMan.GetComponent<DamageableComponent>(CEntMan.GetEntity(wall)).TotalDamage.Float(), Is.Zero);
        });
        var damage = SEntMan.GetComponent<DamageableComponent>(SEntMan.GetEntity(wall));
        Assert.That(damage.TotalDamage.Float(), Is.Zero);
        await RunTicks(16);
        await Client.WaitPost(() => visuals.FrameUpdate(TickPeriod));
        Assert.That(damage.TotalDamage.Float(), Is.Positive);
        Assert.That(Shots(SEntMan, weapon), Is.Empty);
        Assert.That(visuals.PredictedTracerCount, Is.Zero);
    }

    [Test]
    public async Task RejectedShotClearsWhenServerCatchesUp()
    {
        await Configure(true, 30);
        var gun = await PlaceInHands("WeaponShotgunSawn");
        var combat = Server.System<SharedCombatModeSystem>();
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, true));
        await RunTicks(30);
        var visuals = Client.System<InfantryShotVisualsSystem>();
        await Server.WaitPost(() => combat.SetInCombatMode(SPlayer, false));
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Down, new NetCoordinates(Player, 10f, 0f));
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Up);
        Assert.That(visuals.PredictedTracerCount, Is.EqualTo(6));
        await RunTicks(16);
        await Client.WaitPost(() => visuals.FrameUpdate(TickPeriod));
        Assert.That(visuals.PredictedTracerCount, Is.Zero);
        Assert.That(Shots(SEntMan, SEntMan.GetEntity(gun)), Is.Empty);
        Assert.That(CEntMan.GetComponent<BallisticAmmoProviderComponent>(CEntMan.GetEntity(gun)).Count, Is.EqualTo(2));
    }

    [TestCase(SelectiveFire.SemiAuto, 1)]
    [TestCase(SelectiveFire.Burst, 3)]
    [TestCase(SelectiveFire.FullAuto, 6)]
    public async Task TriggerCadence(SelectiveFire mode, int shots)
    {
        await Configure(true, 30);
        var gun = await PlaceInHands("WeaponRifleXlr556");
        var weapon = SEntMan.GetEntity(gun);
        var guns = Server.System<SharedGunSystem>();
        await Server.WaitPost(() =>
        {
            Server.System<SharedCombatModeSystem>().SetInCombatMode(SPlayer, true);
            guns.SetBoltClosed(weapon, SEntMan.GetComponent<ChamberMagazineAmmoProviderComponent>(weapon), true, SPlayer);
            var component = SEntMan.GetComponent<GunComponent>(weapon);
            for (var i = 0; i < 3 && component.SelectedMode != mode; i++)
                guns.CycleFire(weapon, component, SPlayer);
        });
        await RunTicks(35);
        Assert.That(CEntMan.GetComponent<GunComponent>(CEntMan.GetEntity(gun)).SelectedMode, Is.EqualTo(mode));
        var aim = new NetCoordinates(Player, 10f, 0f);
        await SetKey(EngineKeyFunctions.Use, BoundKeyState.Down, aim);
        var visuals = Client.System<InfantryShotVisualsSystem>();
        Assert.That(visuals.PredictedTracerCount, Is.EqualTo(1));
        var clientGun = CEntMan.GetComponent<GunComponent>(CEntMan.GetEntity(gun));
        var predicted = new HashSet<EntityUid>();
        for (var tick = 0; tick < 35; tick++)
        {
            if (tick == (mode == SelectiveFire.Burst ? 0 : 15))
                await SetKey(EngineKeyFunctions.Use, BoundKeyState.Up, aim);
            await Client.WaitAssertion(() =>
            {
                if (mode == SelectiveFire.FullAuto && tick < 15 && Client.System<SharedGunSystem>().CanShoot(clientGun))
                    CEntMan.RaisePredictiveEvent(new RequestShootEvent { Gun = gun, Coordinates = aim });
                var query = CEntMan.EntityQueryEnumerator<InfantryShotVisualsComponent>();
                while (query.MoveNext(out var uid, out _))
                    if (CEntMan.IsClientSide(uid))
                        predicted.Add(uid);
            });
            await RunTicks(1);
        }
        Assert.That(predicted, Has.Count.EqualTo(shots));
        Assert.That(Shots(SEntMan, weapon), Has.Count.EqualTo(shots));
        Assert.That(SEntMan.GetComponent<GunComponent>(weapon).ShotCounter, Is.Zero);
        Assert.That(SEntMan.GetComponent<GunComponent>(weapon).BurstActivated, Is.False);
    }

    [Test]
    public async Task BallisticTurret()
    {
        await Configure(true, 30);
        var turret = await SpawnTarget("WeaponTurretNanoTrasen");
        await Server.WaitAssertion(() =>
        {
            var guns = Server.System<SharedGunSystem>();
            var uid = SEntMan.GetEntity(turret);
            Assert.That(guns.TryGetGun(uid, out var gun));
            Assert.That(guns.CanPredictGun(uid, gun), Is.False);
            guns.AttemptShoot(uid, uid, gun.Comp, new EntityCoordinates(uid, 10f, 0f));
            var shot = Shots(SEntMan, uid).Single();
            Assert.That(SEntMan.GetComponent<ProjectileComponent>(shot).Shooter, Is.EqualTo(uid));
            Assert.That(SEntMan.HasComponent<PredictedProjectileServerComponent>(shot), Is.False);
        });
        await RunTicks(8);
        Assert.That(Client.System<InfantryShotVisualsSystem>().PredictedTracerCount, Is.Zero);
    }

    [Test]
    public async Task TimedShipFire()
    {
        await Configure(true, 30);
        await SpawnTarget("HardpointBallisticLight");
        var turret = await SpawnTarget("WeaponTurretShard");
        var weapon = SEntMan.GetEntity(turret);
        var gun = SEntMan.GetComponent<GunComponent>(weapon);
        await Server.WaitPost(() => Server.System<SharedGunSystem>().AttemptShots(SPlayer, weapon, gun,
            new EntityCoordinates(weapon, 100f, 0f), TimeSpan.FromSeconds(0.2), phaseProjectiles: true));
        await RunTicks(1);
        var slug = Shots(SEntMan, weapon).Single();
        Assert.That(SEntMan.GetComponent<ProjectileComponent>(slug).Shooter, Is.EqualTo(weapon));
        Assert.That(SEntMan.HasComponent<ProjectileGridPhaseComponent>(slug));
        Assert.That(SEntMan.HasComponent<InfantryShotVisualsComponent>(slug), Is.False);
        await RunTicks(10);
        Assert.That(gun.PhaseProjectiles, Is.False);
        Assert.That(gun.ShootCoordinates, Is.Null);
        Assert.That(Client.System<InfantryShotVisualsSystem>().PredictedTracerCount, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ShipShard(bool prediction)
    {
        await Configure(prediction);
        await SpawnTarget("HardpointBallisticLight");
        var turret = await SpawnTarget("WeaponTurretShard");
        await Server.WaitAssertion(() =>
        {
            var gun = SEntMan.GetEntity(turret);
            var guns = Server.System<SharedGunSystem>();
            Assert.That(guns.TryGetGun(gun, out var mounted));
            Assert.That(guns.TryGetGun(SPlayer, out _), Is.False);
            Assert.That(SEntMan.HasComponent<FireControllableComponent>(gun));
            Assert.That(SEntMan.HasComponent<ShipGunClassComponent>(gun));
            Assert.That(guns.CanPredictGun(SPlayer, mounted), Is.False);
            guns.AttemptShoot(SPlayer, gun, mounted.Comp, new EntityCoordinates(gun, 100f, 0f));
            var slug = Shots(SEntMan, gun).Single();
            Assert.That(SEntMan.HasComponent<ShipWeaponProjectileComponent>(slug));
            Assert.That(SEntMan.HasComponent<InfantryShotVisualsComponent>(slug), Is.False);
            var target = SEntMan.SpawnAttachedTo("MobHuman", new EntityCoordinates(gun, 100f, 0f));
            Assert.That(SEntMan.HasComponent<LagCompensationComponent>(target));
            var ev = new PreventCollideEvent(slug, target,
                SEntMan.GetComponent<PhysicsComponent>(slug), SEntMan.GetComponent<PhysicsComponent>(target),
                SEntMan.GetComponent<FixturesComponent>(slug).Fixtures["projectile"],
                SEntMan.GetComponent<FixturesComponent>(target).Fixtures.Values.First());
            SEntMan.EventBus.RaiseLocalEvent(slug, ref ev);
            Assert.Multiple(() =>
            {
                Assert.That(ev.Cancelled, Is.False);
                Assert.That(SEntMan.HasComponent<PredictedProjectileServerComponent>(slug), Is.False);
                Assert.That(SEntMan.HasComponent<PredictedProjectileClientComponent>(slug), Is.False);
                Assert.That(SEntMan.HasComponent<PredictedProjectileHitComponent>(slug), Is.False);
            });
        });
    }
}
