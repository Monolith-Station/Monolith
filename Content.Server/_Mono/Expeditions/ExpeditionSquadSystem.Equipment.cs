using Content.Server.Hands.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Explosion.Components;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private ActionBlockerSystem _actions = default!;

    private void PackExplosives(Entity<ExpeditionSoldierComponent> ent)
    {
        if (ent.Comp.Grenade == null && ent.Comp.Charge == null ||
            !_inventory.TryGetSlotEntity(ent, ent.Comp.RigSlot, out var rig) || !HasComp<StorageComponent>(rig))
            return;

        if (ent.Comp.Grenade is { } grenade)
            ent.Comp.GrenadeItem = Pack(ent, rig.Value, grenade.Item);
        if (ent.Comp.Charge is { } charge && Transform(ent).GridUid is { } grid && IsBreachSite(grid, ent, issuing: true))
            ent.Comp.ChargeItem = Pack(ent, rig.Value, charge.Item);
    }

    private void PackEquipment(Entity<ExpeditionSoldierComponent> ent)
    {
        if (!_inventory.TryGetSlotEntity(ent, ent.Comp.RigSlot, out var rig) || !HasComp<StorageComponent>(rig))
            return;

        if (ent.Comp.Sidearm is { } pistol)
            ent.Comp.SidearmItem = Pack(ent, rig.Value, pistol);
        if (ent.Comp.Dressing is { } dressing)
            ent.Comp.DressingItem = Pack(ent, rig.Value, dressing, ent.Comp.DressingCount);
        if (ent.Comp.Mesh is { } mesh)
            ent.Comp.MeshItem = Pack(ent, rig.Value, mesh, ent.Comp.MeshCount);
        if (ent.Comp.Flare is { } flare)
            ent.Comp.FlareItem = Pack(ent, rig.Value, flare);
        if (ent.Comp.Defibrillator is { } defibrillator)
            ent.Comp.DefibrillatorItem = Pack(ent, rig.Value, defibrillator);
    }

    private EntityUid Pack(EntityUid uid, EntityUid rig, EntProtoId prototype, int count = 1)
    {
        if (count <= 0)
            return default;
        var item = SpawnAtPosition(prototype, Transform(uid).Coordinates);
        if (count > 1 && TryComp<StackComponent>(item, out var stack))
            EntityManager.System<SharedStackSystem>().SetCount(item, count, stack);
        if (_storage.Insert(rig, item, out _, playSound: false, stackAutomatically: false))
            return item;

        QueueDel(item);
        return default;
    }

    private bool InRig(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid item)
    {
        return item.IsValid() && !TerminatingOrDeleted(item) &&
               _inventory.TryGetSlotEntity(uid, soldier.RigSlot, out var rig) &&
               TryComp<StorageComponent>(rig, out var storage) && storage.Container.Contains(item);
    }

    internal bool HasBackup(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        var item = soldier.SidearmItem;
        if (!InRig(uid, soldier, item) || !HasComp<GunComponent>(item))
            return false;

        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(item, ref ammo);
        return ammo.Count > 0;
    }

    internal bool DrawBackup(EntityUid uid, ExpeditionSoldierComponent soldier, bool replacing)
    {
        var enemy = soldier.LastEnemy;
        if (replacing && (soldier.HeardOnly || _timing.CurTime >= soldier.AlertUntil || !_mobs.IsAlive(enemy) ||
            !_examine.InRangeUnOccluded(uid, enemy, soldier.SidearmRange) || _factions.IsEntityFriendly(uid, enemy)))
            return false;

        if (!HasBackup(uid, soldier) || !TakeEquipment(uid, soldier, soldier.SidearmItem))
            return false;

        if (TryComp<ChamberMagazineAmmoProviderComponent>(soldier.SidearmItem, out var chamber))
            EntityManager.System<GunSystem>().SetBoltClosed(soldier.SidearmItem, chamber, true, uid);
        return true;
    }

    private bool TakeEquipment(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid item, bool medicine = false)
    {
        if (HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || !_actions.CanInteract(uid, item))
            return false;

        if (!InRig(uid, soldier, item) && (!medicine || !TryComp<ExpeditionScavengerComponent>(uid, out var scavenger) ||
            !_inventory.TryGetSlotEntity(uid, scavenger.BagSlot, out var pack) || !TryComp<StorageComponent>(pack, out var bag) ||
            !bag.Container.Contains(item)))
            return false;

        if (_hands.GetActiveItem(uid) is { } gun)
        {
            if (!HasComp<GunComponent>(gun))
                return false;

            if (gun == soldier.SidearmItem)
                ReturnEquipment(uid, soldier, gun);
            else
            {
                ExpeditionWeaponOperator.Stow(EntityManager, uid, soldier, gun);
                if (soldier.SlungGun != gun)
                    return false;
            }
        }

        return _hands.TryPickup(uid, item);
    }

    public void ReturnEquipment(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid item)
    {
        if (!item.IsValid() || HasComp<ActorComponent>(uid) || _hands.GetActiveItem(uid) != item ||
            TerminatingOrDeleted(item))
            return;

        if (item == soldier.TreatmentItem && item != soldier.DressingItem && item != soldier.MeshItem &&
            TryComp<ExpeditionScavengerComponent>(uid, out var scavenger) &&
            _inventory.TryGetSlotEntity(uid, scavenger.BagSlot, out var pack) && HasComp<StorageComponent>(pack) &&
            _storage.Insert(pack.Value, item, out _, user: uid))
            return;

        if (HasComp<ActiveTimerTriggerComponent>(item) ||
            !_inventory.TryGetSlotEntity(uid, soldier.RigSlot, out var rig) || !HasComp<StorageComponent>(rig) ||
            !_storage.Insert(rig.Value, item, out _, user: uid, stackAutomatically: false))
            _hands.TryDrop(uid, item);
    }
}
