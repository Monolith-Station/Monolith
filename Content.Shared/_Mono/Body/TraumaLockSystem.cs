using Content.Shared.Interaction.Events;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Content.Shared.Throwing;

namespace Content.Shared._Mono.Body;

public sealed partial class TraumaLockSystem : EntitySystem
{
    [Dependency] private MovementSpeedModifierSystem _movement = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<TraumaLockedComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<TraumaLockedComponent, ComponentShutdown>(OnStop);
        SubscribeLocalEvent<TraumaLockedComponent, RefreshMovementSpeedModifiersEvent>(OnMove);
        SubscribeLocalEvent<TraumaLockedComponent, RefreshWeightlessModifiersEvent>(OnWeightless);
        SubscribeLocalEvent<TraumaLockedComponent, InteractionAttemptEvent>(OnInteract);
        SubscribeLocalEvent<TraumaLockedComponent, AttackAttemptEvent>((_, _, ev) => ev.Cancel());
        SubscribeLocalEvent<TraumaLockedComponent, UseAttemptEvent>((_, _, ev) => ev.Cancel());
        SubscribeLocalEvent<TraumaLockedComponent, ThrowAttemptEvent>((_, _, ev) => ev.Cancel());
        SubscribeLocalEvent<TraumaLockedComponent, DownAttemptEvent>((_, _, ev) => ev.Cancel());
    }

    private void OnInit(Entity<TraumaLockedComponent> ent, ref ComponentInit args) =>
        _movement.RefreshMovementSpeedModifiers(ent, alsoFriction: true);

    private void OnStop(Entity<TraumaLockedComponent> ent, ref ComponentShutdown args) =>
        _movement.RefreshMovementSpeedModifiers(ent, alsoFriction: true);

    private void OnInteract(Entity<TraumaLockedComponent> ent, ref InteractionAttemptEvent args) => args.Cancelled = true;

    private void OnMove(EntityUid uid, TraumaLockedComponent comp, RefreshMovementSpeedModifiersEvent args)
    {
        if (comp.LifeStage <= ComponentLifeStage.Running)
            args.ModifySpeed(comp.SpeedModifier);
    }

    private void OnWeightless(Entity<TraumaLockedComponent> ent, ref RefreshWeightlessModifiersEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ModifyAcceleration(1f, ent.Comp.SpeedModifier);
    }
}
