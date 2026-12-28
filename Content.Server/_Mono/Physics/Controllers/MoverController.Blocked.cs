using Content.Shared.ActionBlocker;
using Content.Shared.Interaction.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Components;
using Robust.Shared.Player;

namespace Content.Server.Physics.Controllers;

public sealed partial class MoverController
{
    [Dependency] private ActionBlockerSystem _movementBlocker = default!;

    private void InitializeBlockedMovers()
    {
        SubscribeLocalEvent<BlockMovementComponent, ComponentInit>(OnMovementBlocked);
        SubscribeLocalEvent<BlockMovementComponent, MobStateChangedEvent>(OnBlockedMobStateChanged);
        SubscribeLocalEvent<BlockMovementComponent, ComponentRemove>(OnMovementUnblocked);
        SubscribeLocalEvent<BlockMovementComponent, PlayerAttachedEvent>(OnBlockedPlayerAttached);
        SubscribeLocalEvent<BlockMovementComponent, PlayerDetachedEvent>(OnBlockedPlayerDetached);
        SubscribeLocalEvent<RelayInputMoverComponent, ComponentRemove>(OnRelayRemoved);
    }

    private bool SkipBlockedMover(EntityUid uid)
    {
        return HasComp<BlockMovementComponent>(uid) && !HasComp<ActorComponent>(uid) &&
               !RelayQuery.HasComp(uid) &&
               (!RelayTargetQuery.TryComp(uid, out var target) || target.LifeStage > ComponentLifeStage.Running);
    }

    private void OnBlockedMobStateChanged(Entity<BlockMovementComponent> ent, ref MobStateChangedEvent args)
    {
        RefreshBlockedMover(ent);
    }

    private void OnMovementBlocked(Entity<BlockMovementComponent> ent, ref ComponentInit args)
    {
        RefreshBlockedMover(ent);
    }

    private void OnMovementUnblocked(Entity<BlockMovementComponent> ent, ref ComponentRemove args)
    {
        RefreshBlockedMover(ent, true);
    }

    private void OnBlockedPlayerAttached(Entity<BlockMovementComponent> ent, ref PlayerAttachedEvent args)
    {
        RefreshBlockedMover(ent);
    }

    private void OnBlockedPlayerDetached(Entity<BlockMovementComponent> ent, ref PlayerDetachedEvent args)
    {
        RefreshBlockedMover(ent);
    }

    private void OnRelayRemoved(Entity<RelayInputMoverComponent> ent, ref ComponentRemove args)
    {
        if (HasComp<BlockMovementComponent>(ent))
            RefreshBlockedMover(ent, true);
    }

    private void RefreshBlockedMover(EntityUid uid, bool updateCanMove = false)
    {
        if (!MoverQuery.TryComp(uid, out var mover) || mover.LifeStage != ComponentLifeStage.Running ||
            Terminating(uid) || TryComp<MobStateComponent>(uid, out var state) && state.CurrentState == MobState.Dead)
            return;

        if (updateCanMove)
            _movementBlocker.UpdateCanMove(uid, mover);

        UpdateMoverStatus((uid, mover));
    }
}
