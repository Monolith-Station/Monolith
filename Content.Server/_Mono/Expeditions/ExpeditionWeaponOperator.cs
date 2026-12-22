using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionArmedPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entities = default!;

    [DataField]
    public bool Armed = true;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        return Armed == (IsSlung(_entities, owner, soldier) || _entities.System<GunSystem>().TryGetGun(owner, out _));
    }

    public static bool IsSlung(IEntityManager entities, EntityUid owner, ExpeditionSoldierComponent soldier)
    {
        return soldier.SlungGun.IsValid() &&
               entities.System<InventorySystem>().TryGetSlotEntity(owner, soldier.SlingSlot, out var gun) &&
               gun == soldier.SlungGun;
    }
}

public sealed partial class ExpeditionWeaponOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField]
    public bool Reload;

    [DataField]
    public bool Sling;

    public override void Startup(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        soldier.ReloadGun = default;
        if (_entities.HasComponent<ActorComponent>(owner) || !_entities.System<MobStateSystem>().IsAlive(owner))
            return;

        if (!Sling && !Reload && ExpeditionArmedPrecondition.IsSlung(_entities, owner, soldier))
        {
            var hands = _entities.System<SharedHandsSystem>();
            var inventory = _entities.System<InventorySystem>();
            if (hands.GetActiveItem(owner) != null ||
                !inventory.TryUnequip(owner, soldier.SlingSlot, out var weapon, silent: true))
                return;

            if (!hands.TryPickup(owner, weapon.Value, animate: false))
            {
                inventory.TryEquip(owner, weapon.Value, soldier.SlingSlot, silent: true);
                return;
            }
            soldier.SlungGun = default;
        }

        if (!_entities.System<GunSystem>().TryGetGun(owner, out var gun) ||
            _entities.System<ItemSlotsSystem>().GetItemOrNull(gun, "gun_magazine") is not { } magazine ||
            _entities.GetComponent<MetaDataComponent>(magazine).EntityPrototype?.ID != soldier.Magazine.Id)
            return;

        if ((Reload || Sling) && _entities.TryGetComponent<WieldableComponent>(gun, out var wieldable) &&
            wieldable.Wielded && !_entities.System<SharedWieldableSystem>().TryUnwield(gun, wieldable, owner))
            return;

        if (Sling)
        {
            if (_entities.System<InventorySystem>().TryEquip(owner, gun, soldier.SlingSlot, silent: true))
                soldier.SlungGun = gun;
            return;
        }

        soldier.ReloadGun = gun;
        soldier.ReloadMagazine = magazine;
        soldier.ReloadEnd = _timing.CurTime;
        if (!Reload)
            return;

        soldier.Shots = 0;
        soldier.ReloadEnd += soldier.ReloadTime;
        _entities.System<NPCCombatSystem>().StepDuringReload(owner, soldier);
        _entities.System<ExpeditionSquadSystem>().Callout(owner, soldier, ExpeditionCall.Reload);
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        if (Reload)
            _entities.System<NPCSteeringSystem>().Unregister(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner));
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        if (Sling)
            return HTNOperatorStatus.Finished;

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        var gun = soldier.ReloadGun;
        if (!gun.IsValid())
            return HTNOperatorStatus.Failed;

        if (_timing.CurTime < soldier.ReloadEnd)
            return HTNOperatorStatus.Continuing;

        if (_entities.HasComponent<ActorComponent>(owner) || !_entities.System<MobStateSystem>().IsAlive(owner) ||
            !_entities.System<GunSystem>().TryReadyExpeditionGun(owner, gun, soldier.ReloadMagazine, soldier.Magazine, Reload))
            return HTNOperatorStatus.Failed;

        if (_entities.TryGetComponent<WieldableComponent>(gun, out var wieldable) && !wieldable.Wielded &&
            !_entities.System<SharedWieldableSystem>().TryWield(gun, wieldable, owner))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}
