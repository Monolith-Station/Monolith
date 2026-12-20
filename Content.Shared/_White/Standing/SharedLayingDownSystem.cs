using Content.Shared.ActionBlocker;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.DoAfter;
using Content.Shared.Gravity;
using Content.Shared.Hands.Components;
using Content.Shared.Input;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Shuttles.Components; // Mono
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Traits.Assorted; //Mono: Wheelchair user check
using Robust.Shared.Containers;
using Robust.Shared.Input.Binding;
using Robust.Shared.Player;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Content.Shared._White.Standing;

// Mono
public abstract partial class SharedLayingDownSystem : EntitySystem
{
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ToggleStanding, InputCmdHandler.FromDelegate(ToggleStanding, handle: false, outsidePrediction: false))
            .Register<SharedLayingDownSystem>();

        SubscribeLocalEvent<LayingDownComponent, StandingUpDoAfterEvent>(OnStandingUpDoAfter);
        SubscribeLocalEvent<LayingDownComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<LayingDownComponent, EntParentChangedMessage>(OnParentChanged);
        SubscribeLocalEvent<LayingDownComponent, WeightlessnessChangedEvent>(OnWeightlessnessChanged);
        SubscribeLocalEvent<LayingDownComponent, EntGotInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<LayingDownComponent, EntGotRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<LayingDownComponent, BuckledEvent>(OnBuckled);
        SubscribeLocalEvent<LayingDownComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<LayingDownComponent, DownedEvent>(OnDowned);
        SubscribeLocalEvent<LayingDownComponent, StoodEvent>(OnStood);
        InitializeCrawling();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<SharedLayingDownSystem>();
    }

    protected abstract bool WantsAutoGetUp(EntityUid uid);

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<PendingStandComponent, LayingDownComponent, StandingStateComponent>();
        while (query.MoveNext(out var uid, out _, out var laying, out var standing))
        {
            if (laying.StandBlockedUntil > _timing.CurTime || HasComp<KnockedDownComponent>(uid) || HasComp<StunnedComponent>(uid)
                || HasComp<PilotComponent>(uid) || !_blocker.CanMove(uid))
                continue;

            RemComp<PendingStandComponent>(uid);
            TryStandUp(uid, laying, standing);
        }
    }

    private void ToggleStanding(ICommonSession? session)
    {
        if (session?.AttachedEntity is not { } uid ||
            !TryComp<LayingDownComponent>(uid, out var laying) ||
            !TryComp<StandingStateComponent>(uid, out var standing))
            return;

        if (standing.Standing)
            TryLieDown(uid, laying, standing);
        else if (standing.StandUpDoAfter.HasValue || HasComp<PendingStandComponent>(uid))
            CancelStand(uid);
        else
            TryStandUp(uid, laying, standing);
    }

    private bool CanChangePosture(EntityUid uid)
    {
        return !TerminatingOrDeleted(uid) && _mobState.IsAlive(uid) && !HasComp<LegsParalyzedComponent>(uid) &&
               !_buckle.IsBuckled(uid) && !_container.IsEntityInContainer(uid);
    }

    public bool CanLieDown(EntityUid uid)
    {
        return _gravity.EntityOnGravitySupportingGridOrMap(uid) && !_gravity.IsWeightless(uid);
    }

    public bool TryLieDown(EntityUid uid, LayingDownComponent? layingDown = null, StandingStateComponent? standingState = null)
    {
        if (!Resolve(uid, ref standingState, false) || !standingState.Standing ||
            !Resolve(uid, ref layingDown, false) || !CanChangePosture(uid) || !CanLieDown(uid) ||
            !_blocker.CanMove(uid) || HasComp<KnockedDownComponent>(uid))
            return false;

        return _standing.Down(uid, standingState: standingState);
    }

    public void RequestAutoStand(EntityUid uid)
    {
        if (HasComp<LayingDownComponent>(uid) && _standing.IsDown(uid) && CanChangePosture(uid) && WantsAutoGetUp(uid))
            EnsureComp<PendingStandComponent>(uid);
    }

    private void CancelStand(EntityUid uid)
    {
        RemComp<PendingStandComponent>(uid);
        _standing.CancelStandUp(uid);
    }

    public bool TryStandUp(EntityUid uid, LayingDownComponent? layingDown = null, StandingStateComponent? standingState = null)
    {
        if (!Resolve(uid, ref standingState, false) || standingState.CurrentState != StandingState.Lying ||
            !Resolve(uid, ref layingDown, false) || !CanChangePosture(uid))
            return false;

        if (layingDown.StandBlockedUntil > _timing.CurTime || HasComp<KnockedDownComponent>(uid) || HasComp<StunnedComponent>(uid))
        {
            EnsureComp<PendingStandComponent>(uid);
            return true;
        }

        if (!_blocker.CanMove(uid) || !_standing.CanStand(uid) || !TryComp<DoAfterComponent>(uid, out var doAfter))
            return false;

        var delay = layingDown.StandingUpTime;
        if (TryComp<HandsComponent>(uid, out var hands) && hands.Count > 0)
            delay *= (float) hands.Count / (hands.Count + hands.CountFreeHands());

        var args = new DoAfterArgs(EntityManager, uid, delay, new StandingUpDoAfterEvent(), uid)
        {
            BreakOnDamage = true,
            DamageThreshold = layingDown.DamageThreshold,
            BreakOnHandChange = false,
            RequireCanInteract = false,
            MultiplyDelay = false, // Goobstation
        };

        standingState.StandUpDoAfter = doAfter.NextId;
        if (!_doAfter.TryStartDoAfter(args, doAfter))
        {
            standingState.StandUpDoAfter = null;
            return false;
        }

        Dirty(uid, standingState);
        return true;
    }

    private void OnStandingUpDoAfter(Entity<LayingDownComponent> ent, ref StandingUpDoAfterEvent args)
    {
        if (!TryComp<StandingStateComponent>(ent, out var standing) || standing.StandUpDoAfter != args.DoAfter.Index)
            return;

        standing.StandUpDoAfter = null;
        Dirty(ent, standing);
        if (args.Handled || args.Cancelled)
            return;

        if (!_blocker.CanMove(ent))
        {
            RequestAutoStand(ent);
            return;
        }

        if (CanFinishStanding(ent, standing))
            args.Handled = _standing.Stand(ent, standing);
    }

    private void OnShutdown(Entity<LayingDownComponent> ent, ref ComponentShutdown args)
    {
        if (_timing.ApplyingState || args.LifeStage >= EntityLifeStage.Terminating)
            return;

        ClearCrawling(ent);
        if (_standing.IsDown(ent) && !_standing.Stand(ent))
            _movement.RefreshMovementSpeedModifiers(ent, alsoFriction: true);
    }

    private void OnMobStateChanged(Entity<LayingDownComponent> ent, ref MobStateChangedEvent args)
    {
        if (!_timing.ApplyingState && args.NewMobState != MobState.Alive)
            ClearCrawling(ent);
    }

    private void OnBuckled(Entity<LayingDownComponent> ent, ref BuckledEvent args)
    {
        if (!_timing.ApplyingState)
            ClearCrawling(ent);
    }

    private void OnInserted(Entity<LayingDownComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        if (!_timing.ApplyingState)
            ClearCrawling(ent);
    }

    private void OnRemoved(Entity<LayingDownComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        if (_timing.ApplyingState || !_standing.IsDown(ent) || !CanChangePosture(ent))
            return;

        if (!CanLieDown(ent))
            OnGravityLost(ent);
        else if (HasComp<KnockedDownComponent>(ent))
            RequestAutoStand(ent);
        else
            _alerts.ShowAlert(ent, KnockdownAlert);
    }

    private void OnParentChanged(Entity<LayingDownComponent> ent, ref EntParentChangedMessage args)
    {
        // If the entity is not on a grid, try to make it stand up to avoid issues
        if (!_timing.ApplyingState && _standing.IsDown(ent) && !_gravity.EntityOnGravitySupportingGridOrMap((ent, args.Transform)))
            OnGravityLost(ent);
    }

    private void OnWeightlessnessChanged(Entity<LayingDownComponent> ent, ref WeightlessnessChangedEvent args)
    {
        if (!_timing.ApplyingState && args.Weightless && _standing.IsDown(ent))
            OnGravityLost(ent);
    }

    private void OnGravityLost(EntityUid uid)
    {
        if (!CanChangePosture(uid))
            return;

        CancelStand(uid);
        _status.TryRemoveStatusEffect(uid, "KnockedDown");
        _standing.Stand(uid);
    }
}

[Serializable, NetSerializable]
public sealed partial class StandingUpDoAfterEvent : SimpleDoAfterEvent;
