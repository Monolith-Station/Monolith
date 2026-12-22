using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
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

public sealed partial class ExpeditionWeaponOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    [DataField]
    public bool Reload;

    [DataField]
    public bool Sling;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (Sling || Reload)
            return (true, null);

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        return (_entities.System<GunSystem>().TryGetGun(owner, out _) || IsSlung(owner, soldier), null);
    }

    private bool IsSlung(EntityUid owner, ExpeditionSoldierComponent soldier)
    {
        return soldier.SlungGun.IsValid() &&
               _entities.System<InventorySystem>().TryGetSlotEntity(owner, soldier.SlingSlot, out var gun) &&
               gun == soldier.SlungGun;
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        soldier.ReloadGun = default;
        if (_entities.HasComponent<ActorComponent>(owner) || !_entities.System<MobStateSystem>().IsAlive(owner))
            return;

        if (!Sling && !Reload && IsSlung(owner, soldier))
        {
            if (!_entities.System<SharedHandsSystem>().TryPickup(owner, soldier.SlungGun, animate: false))
                return;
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

        soldier.ReloadEnd += soldier.ReloadTime;
        _entities.System<ExpeditionSquadSystem>().Callout(owner, soldier, ExpeditionCall.Reload);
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
