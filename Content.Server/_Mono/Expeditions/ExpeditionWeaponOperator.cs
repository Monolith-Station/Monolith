using System.Threading;
using System.Threading.Tasks;
using Content.Server.Movement.Components;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.NPC.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._RMC14.Wieldable.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Weapons.Ranged.Components;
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

    [DataField]
    public bool Backup;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        return Armed == (IsSlung(_entities, owner, soldier) || _entities.System<GunSystem>().TryGetGun(owner, out _)) &&
               (!Backup || _entities.System<ExpeditionSquadSystem>().HasBackup(owner, soldier));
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
    public float TopOff;

    [DataField]
    public bool Sling;

    [DataField]
    public bool Backup;

    internal static bool Draw(IEntityManager entities, EntityUid owner, ExpeditionSoldierComponent soldier)
    {
        var hands = entities.System<SharedHandsSystem>();
        var inventory = entities.System<InventorySystem>();
        if (hands.GetActiveItem(owner) != null || !ExpeditionArmedPrecondition.IsSlung(entities, owner, soldier) ||
            !inventory.TryUnequip(owner, soldier.SlingSlot, out var weapon, silent: true))
            return false;

        if (!hands.TryPickup(owner, weapon.Value, animate: false))
        {
            inventory.TryEquip(owner, weapon.Value, soldier.SlingSlot, silent: true);
            return false;
        }

        soldier.SlungGun = default;
        return true;
    }

    public static bool Watch(IEntityManager entities, EntityUid owner, ExpeditionSoldierComponent soldier)
    {
        var gun = entities.System<SharedHandsSystem>().GetActiveItem(owner) ?? soldier.SlungGun;
        if (!gun.IsValid() || !entities.HasComponent<GunComponent>(gun) ||
            soldier.Assault == null && (!entities.TryGetComponent<EyeCursorOffsetComponent>(gun, out var scope) || scope.MaxOffset <= 0) ||
            entities.HasComponent<ActorComponent>(owner) || !entities.System<MobStateSystem>().IsAlive(owner) ||
            gun == soldier.SlungGun && !Draw(entities, owner, soldier))
            return false;

        return !entities.TryGetComponent<WieldableComponent>(gun, out var wieldable) || wieldable.Wielded ||
               entities.System<SharedWieldableSystem>().TryWield(gun, wieldable, owner);
    }

    internal static void Lower(IEntityManager entities, EntityUid owner, ExpeditionSoldierComponent soldier, float? travel = null)
    {
        if (entities.HasComponent<ActorComponent>(owner) || !entities.System<MobStateSystem>().IsAlive(owner) ||
            entities.System<SharedHandsSystem>().GetActiveItem(owner) is not { } gun ||
            !entities.HasComponent<GunComponent>(gun) || !entities.TryGetComponent<WieldableComponent>(gun, out var wield) ||
            !wield.Wielded || !entities.TryGetComponent<SpeedModifiedOnWieldComponent>(gun, out var penalty) ||
            penalty.SprintModifier >= 1f)
            return;

        if (travel is { } distance)
        {
            if (distance <= soldier.StepDistance || !entities.TryGetComponent<MovementSpeedModifierComponent>(owner, out var speed))
                return;

            var delay = entities.TryGetComponent<WieldDelayComponent>(gun, out var raise) ? raise.ModifiedDelay : TimeSpan.Zero;
            var savedDistance = distance * (1 - penalty.SprintModifier);
            if (savedDistance <= speed.CurrentSprintSpeed * (delay + soldier.ReadyAimTime).TotalSeconds)
                return;
        }

        entities.System<SharedWieldableSystem>().TryUnwield(gun, wield, owner);
    }

    public static void Stow(IEntityManager entities, EntityUid owner, ExpeditionSoldierComponent soldier, EntityUid gun)
    {
        if (entities.TryGetComponent<WieldableComponent>(gun, out var wieldable) && wieldable.Wielded &&
            !entities.System<SharedWieldableSystem>().TryUnwield(gun, wieldable, owner))
            return;

        if (entities.System<InventorySystem>().TryEquip(owner, gun, soldier.SlingSlot, silent: true))
        {
            soldier.SlungGun = gun;
            soldier.DroppedGun = default;
        }
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (TopOff <= 0)
            return (true, null);
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        return (CanTopOff(owner, soldier), null);
    }

    private bool CanTopOff(EntityUid owner, ExpeditionSoldierComponent soldier)
    {
        if (!Reload || soldier.Contact.IsValid() || _timing.CurTime < soldier.AlertUntil ||
            soldier.Rescue != null || soldier.Covering != null || soldier.Breach != null)
            return false;
        var gun = _entities.System<SharedHandsSystem>().GetActiveItem(owner);
        if (gun == null && ExpeditionArmedPrecondition.IsSlung(_entities, owner, soldier))
            gun = soldier.SlungGun;
        return gun is { } weapon && weapon != soldier.SidearmItem &&
               _entities.System<GunSystem>().CanTopOffExpeditionGun(weapon, soldier.Magazine, TopOff);
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        soldier.ReloadGun = default;
        if (_entities.HasComponent<ActorComponent>(owner) || !_entities.System<MobStateSystem>().IsAlive(owner))
            return;

        if (TopOff > 0)
        {
            if (!CanTopOff(owner, soldier))
                return;
            if (_entities.System<SharedHandsSystem>().GetActiveItem(owner) == null && !Draw(_entities, owner, soldier))
                return;
        }
        else if (soldier.SidearmItem.IsValid())
        {
            var hands = _entities.System<SharedHandsSystem>();
            var held = hands.GetActiveItem(owner);
            if (held == soldier.SidearmItem)
            {
                if (Sling || Reload)
                {
                    _entities.System<ExpeditionSquadSystem>().ReturnEquipment(owner, soldier, soldier.SidearmItem);
                    if (!Reload || !Draw(_entities, owner, soldier))
                        return;
                }
                else
                {
                    soldier.ReloadGun = soldier.SidearmItem;
                    return;
                }
            }
            else if (Backup || Reload && held != null)
            {
                if (_entities.System<ExpeditionSquadSystem>().DrawBackup(owner, soldier, Reload))
                {
                    soldier.ReloadGun = soldier.SidearmItem;
                    soldier.Shots = 0;
                    soldier.NextShot = _timing.CurTime + soldier.ReadyAimTime;
                    return;
                }
                if (Backup)
                    return;
            }
        }

        if (Sling && (soldier.Assault != null || soldier.Squad?.Patrol == null) && Watch(_entities, owner, soldier))
            return;

        if (!Sling && !Reload && soldier.SlungGun.IsValid())
            Draw(_entities, owner, soldier);

        var guns = _entities.System<GunSystem>();
        if (!guns.TryGetGun(owner, out var gun) || !guns.TryExpeditionAmmo(gun, soldier.Magazine, out var magazine))
            return;

        if (Reload && _entities.TryGetComponent<WieldableComponent>(gun, out var wieldable) &&
            wieldable.Wielded && !_entities.System<SharedWieldableSystem>().TryUnwield(gun, wieldable, owner))
            return;

        if (Sling)
        {
            Stow(_entities, owner, soldier, gun);
            return;
        }

        soldier.ReloadGun = gun;
        soldier.ReloadMagazine = magazine;
        soldier.ReloadEnd = _timing.CurTime;
        if (!Reload)
            return;

        soldier.Shots = 0;
        soldier.ReloadEnd += soldier.ReloadTime;
        if (TopOff > 0)
            return;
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
        if (!gun.IsValid() || TopOff > 0 && (soldier.Contact.IsValid() || _timing.CurTime < soldier.AlertUntil))
            return HTNOperatorStatus.Failed;

        if (gun == soldier.SidearmItem)
            return _entities.System<SharedHandsSystem>().GetActiveItem(owner) == gun
                ? HTNOperatorStatus.Finished
                : HTNOperatorStatus.Failed;

        if (_timing.CurTime < soldier.ReloadEnd)
            return HTNOperatorStatus.Continuing;

        if (_entities.HasComponent<ActorComponent>(owner) || !_entities.System<MobStateSystem>().IsAlive(owner) ||
            !_entities.System<GunSystem>().TryReadyExpeditionGun(owner, gun, soldier.ReloadMagazine, soldier.Magazine, Reload, TopOff))
            return HTNOperatorStatus.Failed;

        if (_entities.TryGetComponent<WieldableComponent>(gun, out var wieldable) && !wieldable.Wielded &&
            !_entities.System<SharedWieldableSystem>().TryWield(gun, wieldable, owner))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}
