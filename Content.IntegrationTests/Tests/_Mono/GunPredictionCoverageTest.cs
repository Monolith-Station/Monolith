using System.Collections.Generic;
using System.Linq;
using Content.Client._Mono.Weapons.Ranged.Systems;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._Mono.FireControl;
using Content.Server.Movement.Components;
using Content.Shared._Mono.ShipGuns;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._RMC14.CCVar;
using Content.Shared._RMC14.Weapons.Ranged.Prediction;
using Content.Shared.CombatMode;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Client.GameObjects;
using Robust.Shared;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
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
        await RunTicks(8);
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
        await Client.WaitPost(() =>
        {
            Client.CfgMan.SetCVar(CVars.NetBufferSize, 2);
            Client.CfgMan.SetCVar(CVars.NetPredictLagBias, 0.127f);
        });
        await RunTicks(12);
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
        for (var step = 0; step < interval * requests + 12; step++)
        {
            await Client.WaitAssertion(() =>
            {
                if (step % interval == 0 && step / interval < requests)
                {
                    Assert.That(visuals.PredictedTracerCount, Is.Zero);
                    CEntMan.RaisePredictiveEvent(new RequestShootEvent { Gun = netGun, Coordinates = new NetCoordinates(Player, 10f, 0f) });
                    var count = prediction && closeBolt ? 1 : 0;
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
                    Assert.That(CEntMan.GetComponent<SpriteComponent>(uid).Visible, Is.True);
                }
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
