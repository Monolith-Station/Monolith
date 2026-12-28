using Content.Shared.ActionBlocker;
using Content.Shared.Interaction.Events;
using Content.Shared.Movement.Events;
using Content.Shared.Standing;
using Content.Shared.Throwing;

namespace Content.Shared._Mono.Body;

public sealed partial class TraumaLockSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<TraumaLockedComponent, ComponentStartup>(OnStart);
        SubscribeLocalEvent<TraumaLockedComponent, ComponentShutdown>(OnStop);
        SubscribeLocalEvent<TraumaLockedComponent, UpdateCanMoveEvent>(OnMove);
        SubscribeLocalEvent<TraumaLockedComponent, InteractionAttemptEvent>(OnInteract);
        SubscribeLocalEvent<TraumaLockedComponent, AttackAttemptEvent>((_, _, ev) => ev.Cancel());
        SubscribeLocalEvent<TraumaLockedComponent, UseAttemptEvent>((_, _, ev) => ev.Cancel());
        SubscribeLocalEvent<TraumaLockedComponent, ThrowAttemptEvent>((_, _, ev) => ev.Cancel());
        SubscribeLocalEvent<TraumaLockedComponent, DownAttemptEvent>((_, _, ev) => ev.Cancel());
    }

    private void OnStart(Entity<TraumaLockedComponent> ent, ref ComponentStartup args) => _blocker.UpdateCanMove(ent);
    private void OnStop(Entity<TraumaLockedComponent> ent, ref ComponentShutdown args) => _blocker.UpdateCanMove(ent);
    private void OnInteract(Entity<TraumaLockedComponent> ent, ref InteractionAttemptEvent args) => args.Cancelled = true;

    private void OnMove(EntityUid uid, TraumaLockedComponent comp, UpdateCanMoveEvent args)
    {
        if (comp.LifeStage <= ComponentLifeStage.Running)
            args.Cancel();
    }
}
