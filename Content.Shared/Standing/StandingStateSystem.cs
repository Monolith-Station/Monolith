// HEAVILY EDITED
// if wizden ever does something to this system we're FUCKED
// regards.

// Mono Start
using Content.Shared.DoAfter;
using Content.Shared.Inventory;
// Mono End
using Content.Shared.Movement.Systems;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.Rotation;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Random;
using Robust.Shared.Timing; // Mono

namespace Content.Shared.Standing;

// Mono
public sealed partial class StandingStateSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!; // Mono
    [Dependency] private IRobustRandom _random = default!; // Mono

    // If StandingCollisionLayer value is ever changed to more than one layer, the logic needs to be edited.
    private const int StandingCollisionLayer = (int) CollisionGroup.MidImpassable;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<StandingStateComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<StandingStateComponent, AttemptMobCollideEvent>(OnMobCollide);
        SubscribeLocalEvent<StandingStateComponent, AttemptMobTargetCollideEvent>(OnMobTargetCollide);
        SubscribeLocalEvent<StandingStateComponent, PreventCollideEvent>(PreventCollide); // Mono
        InitializeCollision();
    }

    private void OnShutdown(Entity<StandingStateComponent> ent, ref ComponentShutdown args)
    {
        if (!_timing.ApplyingState && !TerminatingOrDeleted(ent))
            Stand(ent, ent.Comp, force: true);
    }

    private void OnMobTargetCollide(Entity<StandingStateComponent> ent, ref AttemptMobTargetCollideEvent args)
    {
        if (!ent.Comp.Standing)
        {
            args.Cancelled = true;
        }
    }

    private void OnMobCollide(Entity<StandingStateComponent> ent, ref AttemptMobCollideEvent args)
    {
        if (!ent.Comp.Standing)
        {
            args.Cancelled = true;
        }
    }

    public bool IsDown(EntityUid uid, StandingStateComponent? standingState = null)
    {
        return Resolve(uid, ref standingState, false) && !standingState.Standing;
    }

    public bool Down(EntityUid uid,
        bool playSound = true,
        bool force = false,
        StandingStateComponent? standingState = null,
        AppearanceComponent? appearance = null)
    {
        // TODO: This should actually log missing comps...
        if (!Resolve(uid, ref standingState, false))
            return false;

        if (!standingState.Standing)
        {
            CancelStandUp(uid, standingState);
            return true;
        }

        if (!force)
        {
            var msg = new DownAttemptEvent();
            RaiseLocalEvent(uid, msg, false);

            if (msg.Cancelled)
                return false;
        }

        standingState.Standing = false;
        DisableStandingCollision((uid, standingState));
        Dirty(uid, standingState);
        _appearance.SetData(uid, RotationVisuals.RotationState, RotationState.Horizontal, appearance);
        RaiseLocalEvent(uid, new DownedEvent(), false);

        // check if component was just added or streamed to client
        // if true, no need to play sound - mob was down before player could seen that
        if (playSound && standingState.LifeStage > ComponentLifeStage.Starting)
            _audio.PlayPredicted(standingState.DownSound, uid, uid);

        return true;
    }

    public void CancelStandUp(EntityUid uid, StandingStateComponent? standingState = null)
    {
        if (!Resolve(uid, ref standingState, false) || standingState.StandUpDoAfter is not { } id)
            return;

        standingState.StandUpDoAfter = null;
        Dirty(uid, standingState);
        if (_doAfter.IsRunning(uid, id))
            _doAfter.Cancel(uid, id);
    }

    public bool CanStand(EntityUid uid)
    {
        var msg = new StandAttemptEvent();
        RaiseLocalEvent(uid, msg, false);
        return !msg.Cancelled;
    }

    public bool Stand(EntityUid uid,
        StandingStateComponent? standingState = null,
        AppearanceComponent? appearance = null,
        bool force = false)
    {
        // TODO: This should actually log missing comps...
        if (!Resolve(uid, ref standingState, false))
            return false;

        if (standingState.Standing)
            return true;

        if (!force && !CanStand(uid))
            return false;

        CancelStandUp(uid, standingState);
        standingState.Standing = true;
        RestoreStandingCollision((uid, standingState));
        Dirty(uid, standingState);
        _appearance.SetData(uid, RotationVisuals.RotationState, RotationState.Vertical, appearance);
        RaiseLocalEvent(uid, new StoodEvent(), false);
        return true;
    }

    /// Mono Method: Crawling causes some projectiles based on rng to miss you.
    private void PreventCollide(Entity<StandingStateComponent> ent, ref PreventCollideEvent args)
    {
        if (args.Cancelled || ent.Comp.Standing)
            return;

        // ONLY apply collision prevention logic to projectiles
        // This check must come FIRST to prevent non-projectiles from being affected
        if (!TryComp<ProjectileComponent>(args.OtherEntity, out var projectile))
            return;

        // Check distance between shooter and target, if too close, hit always.
        if (projectile.Shooter is { } shooter && _transform.InRange(shooter, ent.Owner, ent.Comp.HitRange))
            return;

        if (_random.Prob(ent.Comp.LyingDodgeChance))
            args.Cancelled = true;
    }
}

[ByRefEvent]
public record struct DropHandItemsEvent();

/// <summary>
/// Subscribe if you can potentially block a down attempt.
/// </summary>
public sealed class DownAttemptEvent : CancellableEntityEventArgs
{
}

/// <summary>
/// Subscribe if you can potentially block a stand attempt.
/// </summary>
public sealed class StandAttemptEvent : CancellableEntityEventArgs
{
}

/// <summary>
/// Mono - Raised when an entity becomes standing
/// </summary>
public sealed class StoodEvent : EntityEventArgs, IInventoryRelayEvent
{
    public SlotFlags TargetSlots => SlotFlags.FEET;
}

/// <summary>
/// Mono - Raised when an entity is not standing
/// </summary>
public sealed class DownedEvent : EntityEventArgs, IInventoryRelayEvent
{
    public SlotFlags TargetSlots => SlotFlags.FEET;
}

/// <summary>
/// Raised after an entity falls down.
/// </summary>
public sealed class FellDownEvent : EntityEventArgs
{
    public EntityUid Uid { get; }

    public FellDownEvent(EntityUid uid)
    {
        Uid = uid;
    }
}

/// <summary>
/// Raised on the entity being thrown due to the holder falling down.
/// </summary>
[ByRefEvent]
public record struct FellDownThrowAttemptEvent(EntityUid Thrower, bool Cancelled = false);
