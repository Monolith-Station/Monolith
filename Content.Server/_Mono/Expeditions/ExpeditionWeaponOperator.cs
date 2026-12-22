using Content.Server.Chat.Systems;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Chat;
using Content.Shared.Containers.ItemSlots;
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

    public override void Startup(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var soldier = _entities.GetComponent<ExpeditionSoldierComponent>(owner);
        soldier.ReloadGun = default;
        if (_entities.HasComponent<ActorComponent>(owner) || !_entities.System<MobStateSystem>().IsAlive(owner) ||
            !_entities.System<GunSystem>().TryGetGun(owner, out var gun) ||
            _entities.System<ItemSlotsSystem>().GetItemOrNull(gun, "gun_magazine") is not { } magazine ||
            _entities.GetComponent<MetaDataComponent>(magazine).EntityPrototype?.ID != soldier.Magazine.Id)
            return;

        soldier.ReloadGun = gun;
        soldier.ReloadMagazine = magazine;
        soldier.ReloadEnd = _timing.CurTime;
        if (!Reload)
            return;

        soldier.ReloadEnd += soldier.ReloadTime;
        var squad = soldier.Squad ??= new();
        if (_timing.CurTime < squad.NextCallout)
            return;

        squad.NextCallout = _timing.CurTime + soldier.CalloutInterval;
        _entities.System<ChatSystem>().TrySendInGameICMessage(owner, Loc.GetString("expedition-squad-reload"),
            InGameICChatType.Speak, hideChat: false, hideLog: true);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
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
