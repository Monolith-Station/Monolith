using System.Numerics;
using Content.Server.Medical.Components;
using Content.Server.Salvage;
using Content.Shared.Cargo.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Examine;
using Content.Shared.Item;
using Content.Shared.Physics;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Whitelist;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionScavengerComponent : Component
{
    [DataField(required: true)]
    public EntityWhitelist Loot = new();

    [DataField(required: true)]
    public TimeSpan Interval;

    [DataField(required: true)]
    public float Reach;

    [DataField(required: true)]
    public Dictionary<string, List<EntProtoId>> Outfit = new();

    [DataField(required: true)]
    public List<EntProtoId> Supplies = new();

    [DataField]
    public string BagSlot = "back";

    [DataField]
    public float AvoidChance;

    [DataField]
    public TimeSpan AvoidTime;

    [DataField]
    public bool Cautious;

    [DataField]
    public int SpoilsCash;

    [DataField]
    public int MedicineReserve;

    [DataField]
    public int SpareMagazines;

    public TimeSpan NextSearch;
    public TimeSpan ReconsiderContact;
    public TimeSpan AmbushUntil;
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    private HashSet<Entity<ItemComponent>> _looseItems = new();
    private Dictionary<ProtoId<DamageTypePrototype>, (float Potency, int Doses)> _carriedMedicine = new();
    private HashSet<EntProtoId> _carriedLoot = new();

    private enum LootTier : byte
    {
        None,
        Utility,
        MedicineReserve,
        Cash,
        Magazine,
        MedicineUpgrade,
        Spoils,
        Treatment,
    }

    private void OutfitScavenger(Entity<ExpeditionSoldierComponent> ent, ExpeditionScavengerComponent scavenger)
    {
        foreach (var (slot, choices) in scavenger.Outfit)
        {
            if (choices.Count != 0)
                Equip(ent, _random.Pick(choices), slot);
        }

        if (scavenger.Supplies.Count != 0 && _inventory.TryGetSlotEntity(ent, scavenger.BagSlot, out var bag) &&
            HasComp<StorageComponent>(bag))
            Pack(ent, bag.Value, _random.Pick(scavenger.Supplies));

        if (_hands.GetActiveItem(ent.Owner) is { } gun &&
            EntityManager.System<ItemSlotsSystem>().GetItemOrNull(gun, "gun_magazine") is { } magazine &&
            MetaData(magazine).EntityPrototype is { } prototype)
            ent.Comp.Magazine = prototype.ID;
    }

    internal void ConsiderAvoidance(EntityUid uid, ExpeditionSoldierComponent soldier, TimeSpan now)
    {
        if (!TryComp<ExpeditionScavengerComponent>(uid, out var scavenger))
            return;

        var ambush = false;
        if (scavenger.Cautious)
        {
            if (HasComp<ActorComponent>(uid))
                return;

            if (!soldier.HeardOnly && scavenger.AmbushUntil != default)
            {
                ambush = now < scavenger.AmbushUntil && soldier.DefensiveUntil == scavenger.AmbushUntil;
                if (soldier.DefensiveUntil == scavenger.AmbushUntil)
                    soldier.DefensiveUntil = default;
                scavenger.AmbushUntil = default;
            }

            if (ShouldWithdraw(uid, soldier) ||
                now < soldier.UnderFireUntil && CountSupport(uid, soldier, soldier.WithdrawRange, 1) == 0 ||
                (ambush || now >= scavenger.ReconsiderContact) && CarryingSpoils(uid, scavenger))
            {
                WithdrawScavenger(soldier, scavenger, now);
                return;
            }

            if (ambush)
            {
                var ready = now + soldier.ReadyAimTime;
                if (soldier.HoldUntil < ready)
                    soldier.HoldUntil = ready;
                return;
            }
        }

        if (now < scavenger.ReconsiderContact)
            return;

        scavenger.ReconsiderContact = now + scavenger.AvoidTime;
        if (!_random.Prob(scavenger.AvoidChance))
            return;

        if (scavenger.Cautious && soldier.HeardOnly && soldier.HeardDoor != null && now >= soldier.DefensiveUntil)
        {
            scavenger.AmbushUntil = soldier.AlertUntil;
            soldier.DefensiveUntil = scavenger.AmbushUntil;
            soldier.HeardDoor = null;
            return;
        }

        if (CountSupport(uid, soldier, soldier.WithdrawRange, 1) == 0)
            ApplyScavengerAvoidance(soldier, now, scavenger.ReconsiderContact);
    }

    private static void WithdrawScavenger(ExpeditionSoldierComponent soldier, ExpeditionScavengerComponent scavenger, TimeSpan now)
    {
        var until = now + scavenger.AvoidTime;
        if (scavenger.ReconsiderContact < until)
            scavenger.ReconsiderContact = until;
        scavenger.AmbushUntil = default;
        soldier.LaneRounds = 0;
        if (soldier.HeardOnly || now >= soldier.DefensiveUntil)
            ApplyScavengerAvoidance(soldier, now, until);
        else if (soldier.DefensiveUntil < until)
            soldier.DefensiveUntil = until;
    }

    private static void ApplyScavengerAvoidance(ExpeditionSoldierComponent soldier, TimeSpan now, TimeSpan until)
    {
        if (soldier.DefensiveUntil < until)
            soldier.DefensiveUntil = until;
        soldier.AssaultUntil = default;
        soldier.HeardDoor = null;
        if (soldier.HeardOnly)
            soldier.IncomingUntil = now + soldier.MoveInterval;
        else
            soldier.NextMove = now;
    }

    private void OnExamineScavenger(EntityUid uid, ExpeditionScavengerComponent scavenger, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !scavenger.Cautious || HasComp<ActorComponent>(uid) ||
            !_inventory.TryGetSlotEntity(uid, scavenger.BagSlot, out var pack) || !TryComp<StorageComponent>(pack, out var bag))
            return;

        foreach (var item in bag.Container.ContainedEntities)
        {
            if (!HasComp<DistrictFiledClaimComponent>(item) || EntityManager.IsQueuedForDeletion(item))
                continue;

            args.PushText(Loc.GetString("district-carbon-satchel"));
            break;
        }
    }

    private bool CarryingSpoils(EntityUid uid, ExpeditionScavengerComponent scavenger)
    {
        if (!_inventory.TryGetSlotEntity(uid, scavenger.BagSlot, out var pack) ||
            !TryComp<StorageComponent>(pack, out var bag))
            return false;

        long cash = 0;
        foreach (var item in bag.Container.ContainedEntities)
        {
            if (EntityManager.IsQueuedForDeletion(item))
                continue;
            if (HasComp<DistrictFiledClaimComponent>(item))
                return true;
            if (scavenger.SpoilsCash > 0 && HasComp<CashComponent>(item))
            {
                cash += CashAmount(item);
                if (cash >= scavenger.SpoilsCash)
                    return true;
            }
        }

        return false;
    }

    internal void Scavenge(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionScavengerComponent scavenger)
    {
        var now = _timing.CurTime;
        scavenger.NextSearch = now + scavenger.Interval;
        if (soldier.Contact.IsValid() || soldier.ReportUntil > now || soldier.UnderFireUntil > now ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || Blinded(uid) || _hands.GetActiveItem(uid) != null ||
            !_inventory.TryGetSlotEntity(uid, scavenger.BagSlot, out var pack) || !TryComp<StorageComponent>(pack, out var bag) ||
            scavenger.Cautious && (soldier.AlertUntil > now || soldier.DefensiveUntil > now || !_actions.CanComplexInteract(uid)))
            return;

        var grid = Transform(uid).GridUid;
        if (grid == null)
            return;
        var point = _transform.GetMapCoordinates(uid);
        if (TryComp<SharedDistrictComponent>(grid, out var district) && district.Deadline > now &&
            district.Objectives.TryGetValue(DistrictOrders.Safe, out var safe) &&
            TryComp<DistrictTargetComponent>(safe, out var target) && target.Unlocked &&
            !EntityManager.IsQueuedForDeletion(safe) && point.InRange(_transform.GetMapCoordinates(safe), scavenger.Reach) &&
            _actions.CanInteract(uid, safe) && _actions.CanComplexInteract(uid) &&
            _interaction.InRangeUnobstructed(uid, safe, scavenger.Reach, CollisionGroup.Impassable) &&
            (!scavenger.Cautious || _examine.InRangeUnOccluded(uid, safe, scavenger.Reach) && CanDistinguish(uid, soldier, safe)) &&
            _interaction.InteractHand(uid, safe))
        {
            if (_hands.GetActiveItem(uid) is { } cash && HasComp<CashComponent>(cash))
                StashLoot(cash);
            return;
        }

        _looseItems.Clear();
        var flags = scavenger.Cautious ? LookupFlags.Dynamic | LookupFlags.Sundries : LookupFlags.Dynamic;
        _lookup.GetEntitiesInRange(point, scavenger.Reach, _looseItems, flags);
        if (_looseItems.Count == 0)
            return;

        EntityUid chosen = default;
        if (scavenger.Cautious)
            chosen = ChooseScavengerLoot(uid, soldier, scavenger, pack.Value, bag, grid.Value, point);
        else
        {
            foreach (var (item, component) in _looseItems)
            {
                if (TerminatingOrDeleted(item) || Transform(item) is not { Anchored: false } xform || xform.ParentUid != grid ||
                    !_whitelist.IsValid(scavenger.Loot, item) || !_storage.CanInsert(pack.Value, item, out _, bag, component) ||
                    !_interaction.InRangeUnobstructed(uid, item, scavenger.Reach, CollisionGroup.Impassable))
                    continue;

                chosen = item;
                if (HasComp<HealingComponent>(item))
                    break;
            }
        }

        if (chosen.IsValid() && _hands.TryPickup(uid, chosen))
            StashLoot(chosen);

        void StashLoot(EntityUid item)
        {
            _storage.Insert(pack.Value, item, out _, user: uid, storageComp: bag);
            if (_hands.GetActiveItem(uid) == item && !EntityManager.IsQueuedForDeletion(item))
                _hands.TryDrop(uid, item);
        }
    }

    private EntityUid ChooseScavengerLoot(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionScavengerComponent scavenger,
        EntityUid pack, StorageComponent bag, EntityUid grid, MapCoordinates point)
    {
        (EntityUid Gun, ItemSlot Slot)? magazine = null;
        if (scavenger.SpareMagazines > 0 && ExpeditionArmedPrecondition.IsSlung(EntityManager, uid, soldier) &&
            EntityManager.System<ItemSlotsSystem>().TryGetSlot(soldier.SlungGun, "gun_magazine", out var slot) && slot.Whitelist != null)
            magazine = (soldier.SlungGun, slot);

        TryComp<DamageableComponent>(uid, out var damage);
        _carriedMedicine.Clear();
        _carriedLoot.Clear();
        var spares = 0;
        var hasFiledClaim = false;
        ReadCarriedLoot(bag, damage, magazine, ref spares, ref hasFiledClaim);
        if (_inventory.TryGetSlotEntity(uid, soldier.RigSlot, out var rig) && rig != pack && TryComp<StorageComponent>(rig, out var storage))
            ReadCarriedLoot(storage, damage, magazine, ref spares, ref hasFiledClaim);
        if (spares >= scavenger.SpareMagazines)
            magazine = null;

        EntityUid chosen = default;
        (LootTier Tier, float Value, float Proximity) best = default;
        foreach (var (item, component) in _looseItems)
        {
            if (TerminatingOrDeleted(item) || EntityManager.IsQueuedForDeletion(item) ||
                Transform(item) is not { Anchored: false } xform || xform.ParentUid != grid ||
                (MetaData(item).Flags & MetaDataFlags.InContainer) != 0 || !_whitelist.IsValid(scavenger.Loot, item))
                continue;

            var (tier, value) = LootPriority(item, scavenger, damage, magazine, hasFiledClaim);
            if (tier == LootTier.None)
                continue;

            var distance = Vector2.DistanceSquared(point.Position, _transform.GetWorldPosition(xform));
            var rank = (tier, value, -distance);
            if (rank.CompareTo(best) <= 0 || !_actions.CanInteract(uid, item) ||
                !_storage.CanInsert(pack, item, out _, bag, component) ||
                !_interaction.InRangeUnobstructed(uid, item, scavenger.Reach) ||
                !_examine.InRangeUnOccluded(uid, item, scavenger.Reach) || !CanDistinguish(uid, soldier, item))
                continue;

            chosen = item;
            best = rank;
        }

        return chosen;
    }

    private void ReadCarriedLoot(StorageComponent storage, DamageableComponent? damage, (EntityUid Gun, ItemSlot Slot)? magazine,
        ref int spares, ref bool hasFiledClaim)
    {
        foreach (var item in storage.Container.ContainedEntities)
        {
            if (EntityManager.IsQueuedForDeletion(item))
                continue;

            hasFiledClaim |= HasComp<DistrictFiledClaimComponent>(item);
            if (MetaData(item).EntityPrototype is { } prototype)
                _carriedLoot.Add(prototype.ID);
            if (MagazineRounds(item, magazine) > 0)
                spares++;
            if (damage == null || !TryComp<HealingComponent>(item, out var healing) || !MedicineFits(damage, healing) ||
                !TryComp<StackComponent>(item, out var stack) || stack.Count <= 0)
                continue;

            foreach (var (type, amount) in healing.Damage.DamageDict)
            {
                if (amount >= 0 || !damage.Damage.DamageDict.ContainsKey(type))
                    continue;

                var (potency, doses) = _carriedMedicine.GetValueOrDefault(type);
                _carriedMedicine[type] = (Math.Max(potency, -(float) amount), doses + stack.Count);
            }
        }
    }

    private (LootTier Tier, float Value) LootPriority(EntityUid item, ExpeditionScavengerComponent scavenger,
        DamageableComponent? damage, (EntityUid Gun, ItemSlot Slot)? magazine, bool hasFiledClaim)
    {
        if (HasComp<CashComponent>(item))
        {
            var cash = CashAmount(item);
            if (cash <= 0)
                return default;
            return (scavenger.SpoilsCash > 0 && cash >= scavenger.SpoilsCash ? LootTier.Spoils : LootTier.Cash, cash);
        }

        if (TryComp<HealingComponent>(item, out var healing))
        {
            if (damage == null || !MedicineFits(damage, healing) || !TryComp<StackComponent>(item, out var stack) || stack.Count <= 0)
                return default;

            var immediate = 0f;
            var upgrade = 0f;
            var reserve = 0f;
            foreach (var (type, amount) in healing.Damage.DamageDict)
            {
                if (amount >= 0 || !damage.Damage.DamageDict.TryGetValue(type, out var injury))
                    continue;

                var power = -(float) amount;
                var (potency, doses) = _carriedMedicine.GetValueOrDefault(type);
                immediate += Math.Max(0f, Math.Min(power, (float) injury) - Math.Min(potency, (float) injury));
                upgrade += Math.Max(0f, power - potency);
                reserve += power * Math.Min(stack.Count, Math.Max(0, scavenger.MedicineReserve - doses));
            }

            if (immediate > 0)
                return (LootTier.Treatment, immediate);
            if (upgrade > 0)
                return (LootTier.MedicineUpgrade, upgrade);
            return reserve > 0 ? (LootTier.MedicineReserve, reserve) : default;
        }

        if (HasComp<BallisticAmmoProviderComponent>(item))
        {
            var rounds = MagazineRounds(item, magazine);
            return rounds > 0 ? (LootTier.Magazine, rounds) : default;
        }

        if (HasComp<DistrictFiledClaimComponent>(item))
            return hasFiledClaim ? default : (LootTier.Spoils, 0);

        return MetaData(item).EntityPrototype is { } prototype && !_carriedLoot.Contains(prototype.ID)
            ? (LootTier.Utility, 0) : default;
    }

    private int CashAmount(EntityUid item)
    {
        return TryComp<StackComponent>(item, out var stack) && stack.StackTypeId.Id == "Credit" && !stack.Unlimited &&
               !stack.Lingering ? Math.Max(0, stack.Count) : 0;
    }

    private static bool MedicineFits(DamageableComponent damage, HealingComponent healing)
    {
        return healing.DamageContainers == null || damage.DamageContainerID is not { } container || healing.DamageContainers.Contains(container);
    }

    private int MagazineRounds(EntityUid item, (EntityUid Gun, ItemSlot Slot)? magazine)
    {
        if (magazine is not { } feed || HasComp<GunComponent>(item) || !HasComp<BallisticAmmoProviderComponent>(item))
            return 0;

        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(item, ref ammo);
        return ammo.Count > 0 && EntityManager.System<ItemSlotsSystem>().CanInsert(feed.Gun, item, null, feed.Slot, swap: true)
            ? ammo.Count : 0;
    }
}
