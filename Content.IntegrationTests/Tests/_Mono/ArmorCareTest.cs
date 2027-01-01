using System.Numerics;
using Content.Server._Mono.Armor;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.Gravity;
using Content.Server.Medical.Components;
using Content.Shared._Mono.Armor;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Alert;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.StatusEffect;
using Content.Shared.Stunnable;
using Content.Shared.Tools.Systems;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class ArmorCareTest
{
    private static DamageSpecifier Hit(string type, int amount) => new() { DamageDict = { [type] = amount } };

    [Test]
    public async Task ReliefPausesWithWearer()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var em = server.EntMan;
        var user = EntityUid.Invalid;
        var ready = TimeSpan.Zero;
        var until = TimeSpan.Zero;
        await server.WaitAssertion(() =>
        {
            user = em.SpawnAttachedTo("MobHuman", map.GridCoords);
            var gear = em.SpawnAttachedTo("ArmorTestPain", map.GridCoords);
            Assert.That(server.System<InventorySystem>().TryEquip(user, gear, "outerClothing"));
            server.System<DamageableSystem>().TryChangeDamage(user, Hit("Blunt", 5), true, targetPart: TargetBodyPart.Torso);
            ready = em.GetComponent<ArmorResponseWearerComponent>(user).PainReady;
            until = em.GetComponent<ArmorReliefComponent>(user).PainUntil;
            maps.SetPaused(map.MapId, true);
        });
        await server.WaitRunTicks(10);
        await server.WaitAssertion(() =>
        {
            maps.SetPaused(map.MapId, false);
            var active = em.GetComponent<ArmorReliefComponent>(user);
            Assert.That(active.PainUntil, Is.GreaterThan(until));
            Assert.That(em.GetComponent<ArmorResponseWearerComponent>(user).PainReady - ready, Is.EqualTo(active.PainUntil - until));
            active.PainUntil = TimeSpan.FromTicks(1);
            server.System<ArmorResponseSystem>().Update(0);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BleedAndReserves()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var blood = server.System<BloodstreamSystem>();
        var care = server.System<ArmorTraumaSystem>();
        var inventory = server.System<InventorySystem>();
        var damage = server.System<DamageableSystem>();
        await server.WaitAssertion(() =>
        {
            (EntityUid User, EntityUid Gear, BloodstreamComponent Blood) Equip(string prototype)
            {
                var user = em.SpawnAttachedTo("MobHuman", map.GridCoords);
                var gear = em.SpawnAttachedTo(prototype, map.GridCoords);
                blood.TryModifyBleedAmount(user, 2);
                Assert.That(inventory.TryEquip(user, gear, "outerClothing"));
                return (user, gear, em.GetComponent<BloodstreamComponent>(user));
            }

            var gel = Equip("ArmorTestGel");
            damage.TryChangeDamage(gel.User, Hit("Piercing", 20), true, targetPart: TargetBodyPart.LeftArm);
            Assert.That(gel.Blood.BleedAmount, Is.EqualTo(4.6f).Within(0.02f));
            Assert.That(em.GetComponent<DamageableComponent>(gel.User).TotalDamage.Float(), Is.EqualTo(20));
            damage.TryChangeDamage(gel.User, Hit("Heat", 2), true, targetPart: TargetBodyPart.LeftArm);
            Assert.That(gel.Blood.BleedAmount, Is.EqualTo(3.6f).Within(0.02f));

            foreach (var (vest, loss) in new[] { ("ArmorTestControl", 6f), ("ArmorTestGel", 5.7f) })
            {
                var patient = Equip(vest);
                var start = blood.GetBloodLevelPercentage(patient.User);
                damage.TryChangeDamage(patient.User, Hit("Slash", 120), true, targetPart: TargetBodyPart.Torso);
                var end = blood.GetBloodLevelPercentage(patient.User);
                var capacity = patient.Blood.BloodMaxVolume;
                Assert.That((start - end) * capacity.Float(), Is.EqualTo(loss).Within(0.02f));
            }

            var mixed = Equip("ArmorTestGel");
            var wound = Hit("Piercing", 5);
            wound.DamageDict["Slash"] = 12;
            damage.TryChangeDamage(mixed.User, wound, true, targetPart: TargetBodyPart.Torso);
            Assert.That(mixed.Blood.BleedAmount, Is.EqualTo(4.6f).Within(0.02f));
            Assert.That(wound.GetTotal().Float(), Is.EqualTo(17));

            var living = Equip("ArmorTestLiving");
            var liner = em.GetComponent<ArmorTraumaComponent>(living.Gear);
            var state = em.GetComponent<ArmorTraumaWearerComponent>(living.User);
            care.TickLining((living.User, living.Blood));
            Assert.That(liner.LiningSpent, Is.Zero);
            state.LiningReady = TimeSpan.Zero;
            care.TickLining((living.User, living.Blood));
            Assert.That(liner.LiningSpent, Is.EqualTo(2 - living.Blood.BleedAmount).Within(0.001));
            damage.TryChangeDamage(living.User, Hit("Blunt", 1), true, targetPart: TargetBodyPart.Torso);
            Assert.That(state.LiningReady, Is.GreaterThan(TimeSpan.Zero));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task StasisExpiryAndTreatment()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var blood = server.System<BloodstreamSystem>();
        var care = server.System<ArmorTraumaSystem>();
        var alerts = server.System<AlertsSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var untreated = EntityUid.Invalid;
        var treated = EntityUid.Invalid;
        var interval = 0;
        var duration = 0;
        await server.WaitAssertion(() =>
        {
            EntityUid Equip(float offset)
            {
                var user = em.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(new Vector2(offset, 0)));
                var gear = em.SpawnAttachedTo("ArmorTestStasis", map.GridCoords);
                Assert.That(server.System<InventorySystem>().TryEquip(user, gear, "outerClothing"));
                var weave = em.GetComponent<ArmorTraumaComponent>(gear);
                Assert.That(server.System<MobThresholdSystem>().TryGetThresholdForState(user, MobState.Critical, out var crit));
                server.System<DamageableSystem>().TryChangeDamage(user, Hit("Shock", crit!.Value.Int() + 1), true,
                    targetPart: TargetBodyPart.Torso);
                Assert.That(care.Holding(user));
                Assert.That(weave.StasisCharges, Is.Zero);
                blood.TryModifyBleedAmount(user, 6);
                var stream = em.GetComponent<BloodstreamComponent>(user);
                Assert.That(stream.BleedAmount, Is.EqualTo(6f));
                Assert.That(alerts.IsShowingAlert(user, stream.BleedingAlert));
                interval = (int) Math.Ceiling(stream.UpdateInterval.TotalSeconds * timing.TickRate);
                duration = (int) Math.Ceiling(weave.StasisDuration.TotalSeconds * timing.TickRate);
                return user;
            }
            untreated = Equip(0);
            treated = Equip(2);
        });
        await server.WaitRunTicks(interval + 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(care.Holding(untreated));
            Assert.That(blood.GetBloodLevelPercentage(untreated), Is.EqualTo(1f));
            Assert.That(em.GetComponent<BloodstreamComponent>(untreated).BleedAmount, Is.LessThan(6f));
            var stream = em.GetComponent<BloodstreamComponent>(treated);
            Assert.That(blood.TryModifyBleedAmount(treated, -stream.BleedAmount));
            Assert.That(alerts.IsShowingAlert(treated, stream.BleedingAlert), Is.False);
        });
        await server.WaitRunTicks(duration);
        await server.WaitAssertion(() =>
        {
            Assert.That(care.Holding(untreated), Is.False);
            Assert.That(blood.GetBloodLevelPercentage(untreated), Is.LessThan(1f));
            Assert.That(blood.GetBloodLevelPercentage(treated), Is.EqualTo(1f));
            Assert.That(em.GetComponent<BloodstreamComponent>(treated).BleedAmount, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TreatmentAndService()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var damage = server.System<DamageableSystem>();
        var hands = server.System<SharedHandsSystem>();
        var tickRate = server.ResolveDependency<IGameTiming>().TickRate;
        var stationary = EntityUid.Invalid;
        var moving = EntityUid.Invalid;
        var liner = EntityUid.Invalid;
        var applicator = EntityUid.Invalid;
        var tools = server.System<SharedToolSystem>();
        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string prototype) => em.SpawnAttachedTo(prototype, map.GridCoords);
            server.System<GravitySystem>().EnableGravity(map.Grid, em.EnsureComponent<GravityComponent>(map.Grid));
            var tech = Spawn("MobHuman");
            applicator = Spawn("NaniteApplicator");
            Assert.That(hands.TryPickup(tech, applicator));
            liner = Spawn("ArmorTestLiving");
            var gear = em.GetComponent<ArmorTraumaComponent>(liner);
            gear.LiningSpent = gear.LiningCapacity;
            gear.ServiceDelay = 3f / tickRate;
            var service = new InteractUsingEvent(tech, applicator, liner, map.GridCoords);
            em.EventBus.RaiseLocalEvent(liner, service);
            Assert.That(service.Handled);
            Assert.That(gear.LiningReserve, Is.Zero);

            EntityUid Treat(float offset)
            {
                var medic = Spawn("MobHuman");
                server.System<SharedTransformSystem>().SetCoordinates(medic, map.GridCoords.Offset(new Vector2(offset, 0)));
                Assert.That(inventory.TryEquip(medic, Spawn("ArmorTestSteady"), "outerClothing"));
                var item = Spawn("ArmorTestTreatment");
                em.GetComponent<HealingComponent>(item).Delay = 3f / tickRate;
                Assert.That(hands.TryPickup(medic, item));
                damage.TryChangeDamage(medic, Hit("Slash", 5), true, targetPart: TargetBodyPart.Torso);
                var interact = new AfterInteractEvent(medic, item, medic, map.GridCoords, true);
                em.EventBus.RaiseLocalEvent(item, interact);
                Assert.That(interact.Handled);
                damage.TryChangeDamage(medic, Hit("Blunt", 4), true, targetPart: TargetBodyPart.Torso);
                return medic;
            }
            stationary = Treat(1f);
            moving = Treat(-1f);
            server.System<SharedTransformSystem>().SetCoordinates(moving, map.GridCoords.Offset(new Vector2(-3, 0)));
        });
        await server.WaitRunTicks(8);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<ArmorTraumaComponent>(liner).LiningSpent, Is.Zero);
            Assert.That(tools.GetWelderFuelAndCapacity(applicator).fuel.Float(), Is.EqualTo(40));
            Assert.That(em.GetComponent<DamageableComponent>(stationary).Damage.DamageDict["Slash"].Float(), Is.Zero);
            Assert.That(em.GetComponent<DamageableComponent>(moving).Damage.DamageDict["Slash"].Float(), Is.EqualTo(5));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RemovalAndCriticalTransitions()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var care = server.System<ArmorTraumaSystem>();
        var damage = server.System<DamageableSystem>();
        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string prototype) => em.SpawnAttachedTo(prototype, map.GridCoords);
            var wearer = Spawn("MobHuman");
            var weave = Spawn("ArmorTestStasis");
            Assert.That(inventory.TryEquip(wearer, weave, "outerClothing"));
            Assert.That(server.System<MobThresholdSystem>().TryGetThresholdForState(wearer, MobState.Critical, out var crit));
            var hit = Hit("Blunt", crit!.Value.Int() + 1);
            damage.TryChangeDamage(wearer, hit, true, targetPart: TargetBodyPart.Torso);
            Assert.That(care.Holding(wearer));
            Assert.That(inventory.TryUnequip(wearer, "outerClothing", force: true));
            Assert.That(care.Holding(wearer), Is.False);
            Assert.That(em.GetComponent<ArmorTraumaComponent>(weave).StasisCharges, Is.Zero);
            var spare = Spawn("ArmorTestStasis");
            Assert.That(inventory.TryEquip(wearer, spare, "outerClothing", force: true));
            Assert.That(care.Holding(wearer), Is.False);
            Assert.That(em.GetComponent<ArmorTraumaComponent>(spare).StasisCharges, Is.EqualTo(1));
            damage.TryChangeDamage(wearer, -hit, true, targetPart: TargetBodyPart.Torso);
            damage.TryChangeDamage(wearer, hit, true, targetPart: TargetBodyPart.Torso);
            Assert.That(care.Holding(wearer));
            damage.TryChangeDamage(wearer, Hit("Asphyxiation", 300), true, targetPart: TargetBodyPart.Torso);
            Assert.That(server.System<MobStateSystem>().IsDead(wearer));
            Assert.That(care.Holding(wearer), Is.False);

            var other = Spawn("MobHuman");
            var pain = Spawn("ArmorTestPain");
            Assert.That(inventory.TryEquip(other, pain, "outerClothing"));
            damage.TryChangeDamage(other, Hit("Blunt", 1), true, targetPart: TargetBodyPart.Torso);
            Assert.That(em.HasComponent<ArmorReliefComponent>(other));
            em.DeleteEntity(pain);
            Assert.That(em.HasComponent<ArmorReliefComponent>(other), Is.False);
            Assert.That(em.GetComponent<ArmorResponseWearerComponent>(other).Suit, Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ImpactTreatmentAndMovement()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var armor = server.System<ArmorResponseSystem>();
        var inventory = server.System<InventorySystem>();
        var damage = server.System<DamageableSystem>();
        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string prototype) => em.SpawnAttachedTo(prototype, map.GridCoords);
            var user = Spawn("MobHuman");
            EntityUid Equip(string prototype)
            {
                if (inventory.TryGetSlotEntity(user, "outerClothing", out _))
                    Assert.That(inventory.TryUnequip(user, "outerClothing"));
                var gear = Spawn(prototype);
                Assert.That(inventory.TryEquip(user, gear, "outerClothing"));
                return gear;
            }

            var control = Spawn("MobHuman");
            Assert.That(armor.ImpactDuration(control, TimeSpan.FromSeconds(5)), Is.EqualTo(TimeSpan.FromSeconds(5)));
            Equip("ArmorTestDampers");
            var duration = armor.ImpactDuration(user, TimeSpan.FromSeconds(5));
            Assert.That(duration, Is.EqualTo(TimeSpan.FromSeconds(2.5)));
            var status = server.System<StatusEffectsSystem>();
            var stuns = server.System<SharedStunSystem>();
            server.System<GravitySystem>().EnableGravity(map.Grid, em.EnsureComponent<GravityComponent>(map.Grid));
            Assert.That(stuns.TryKnockdown(control, duration, true));
            Assert.That(status.TryGetTime(control, "KnockedDown", out var shortKnock));
            Assert.That(shortKnock!.Value.Item2 - shortKnock.Value.Item1, Is.EqualTo(duration));
            Assert.That(stuns.TryKnockdown(control, TimeSpan.FromSeconds(8), true));
            Assert.That(stuns.TryKnockdown(control, duration, true));
            Assert.That(status.TryGetTime(control, "KnockedDown", out var knock));
            Assert.That(knock!.Value.Item2 - knock.Value.Item1, Is.EqualTo(TimeSpan.FromSeconds(8)));

            var actions = server.System<SharedDoAfterSystem>();
            foreach (var steady in new[] { false, true })
            {
                foreach (var prototype in new[] { "ArmorTestTreatment", "Gauze1" })
                {
                    var medic = Spawn("MobHuman");
                    if (steady)
                        Assert.That(inventory.TryEquip(medic, Spawn("ArmorTestSteady"), "outerClothing"));
                    var item = Spawn(prototype);
                    Assert.That(server.System<SharedHandsSystem>().TryPickup(medic, item));
                    damage.TryChangeDamage(medic, Hit("Slash", 5), true, targetPart: TargetBodyPart.Torso);
                    var pending = em.GetComponent<DoAfterComponent>(medic);
                    var id = pending.NextId;
                    var interact = new AfterInteractEvent(medic, item, medic, map.GridCoords, true);
                    em.EventBus.RaiseLocalEvent(item, interact);
                    Assert.That(interact.Handled);
                    Assert.That(actions.GetStatus(medic, id), Is.EqualTo(DoAfterStatus.Running));
                    var procedure = pending.DoAfters[id].Args;
                    Assert.That(procedure.NeedHand && procedure.BreakOnMove);
                    damage.TryChangeDamage(medic, Hit("Blunt", 4), true, targetPart: TargetBodyPart.Torso);
                    var dressing = prototype == "ArmorTestTreatment";
                    Assert.That(actions.GetStatus(medic, id), Is.EqualTo(dressing && !steady ? DoAfterStatus.Cancelled : DoAfterStatus.Running));
                    damage.TryChangeDamage(medic, Hit("Blunt", 12), true, targetPart: TargetBodyPart.Torso);
                    Assert.That(actions.GetStatus(medic, id), Is.EqualTo(dressing ? DoAfterStatus.Cancelled : DoAfterStatus.Running));
                }
            }

            Equip("ArmorTestPain");
            damage.TryChangeDamage(user, Hit("Blunt", 1), true, targetPart: TargetBodyPart.Torso);
            var slow = new ModifySlowOnDamageSpeedEvent(0.6f);
            em.EventBus.RaiseLocalEvent(user, ref slow);
            Assert.That(slow.Speed, Is.EqualTo(0.8f).Within(0.001));
            Equip("ArmorTestPain");
            damage.TryChangeDamage(user, Hit("Blunt", 1), true, targetPart: TargetBodyPart.Torso);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user), Is.False);
            Equip("ArmorTestWind");
            damage.SetAllDamage(user, em.GetComponent<DamageableComponent>(user), 0);
            Assert.That(server.System<MobThresholdSystem>().TryGetThresholdForState(user, MobState.Critical, out var crit));
            var crossing = Hit("Blunt", (crit!.Value * 0.7f).Int() + 1);
            damage.TryChangeDamage(user, crossing, true, targetPart: TargetBodyPart.Torso);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user));
            var gun = Spawn("WeaponPistolViper");
            var guns = server.System<SharedGunSystem>();
            void Fire(bool spent)
            {
                var cartridge = Spawn("Cartridge9x19mmFMJ");
                em.GetComponent<CartridgeAmmoComponent>(cartridge).Spent = spent;
                guns.Shoot(gun, em.GetComponent<GunComponent>(gun), cartridge, map.GridCoords,
                    map.GridCoords.Offset(Vector2.UnitX), out _, user);
            }
            Fire(true);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user));
            Fire(false);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user), Is.False);
            Equip("ArmorTestWind");
            damage.TryChangeDamage(user, Hit("Blunt", -4), true, targetPart: TargetBodyPart.Torso);
            damage.TryChangeDamage(user, Hit("Blunt", 4), true, targetPart: TargetBodyPart.Torso);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user), Is.False);
            damage.TryChangeDamage(user, -crossing, true, targetPart: TargetBodyPart.Torso);
            damage.TryChangeDamage(user, crossing, true, targetPart: TargetBodyPart.Torso);
            Assert.That(em.HasComponent<ArmorReliefComponent>(user));
            var weapon = Spawn("Stunprod");
            em.EventBus.RaiseLocalEvent(weapon, new MeleeHitEvent([], user, weapon, Hit("Blunt", 5), null) { IsHit = false });
            Assert.That(em.HasComponent<ArmorReliefComponent>(user));
            em.EventBus.RaiseLocalEvent(weapon, new MeleeHitEvent([], user, weapon, Hit("Blunt", 5), null));
            Assert.That(em.HasComponent<ArmorReliefComponent>(user), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
