using System.Threading;
using Content.Server.Storage.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Storage.Components;
using Content.Shared.Verbs;
using Robust.Server.Audio;
using Robust.Shared.Audio;
using Timer = Robust.Shared.Timing.Timer;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class DistrictMusterComponent : Component
{
    [DataField(required: true)]
    public TimeSpan WindTime;

    [DataField(required: true)]
    public TimeSpan RingDelay;

    [DataField(required: true)]
    public SoundSpecifier Ring = default!;

    public DoAfterId? Winding;
    public bool WindingCord;
    public CancellationTokenSource? Pending;
    public bool Hooked;
    public bool Spent;
}

[RegisterComponent]
public sealed partial class DistrictBellCordComponent : Component
{
    /// <summary>
    /// The bell in this shelter's bunk room. Hauling the cache away breaks the link.
    /// </summary>
    public EntityUid? Bell;
}

public sealed partial class DistrictMusterSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DistrictMusterComponent, InteractHandEvent>(OnHand);
        SubscribeLocalEvent<DistrictMusterComponent, DoAfterAttemptEvent<DistrictMusterWindEvent>>(OnWindAttempt);
        SubscribeLocalEvent<DistrictMusterComponent, DistrictMusterWindEvent>(OnWind);
        SubscribeLocalEvent<DistrictMusterComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<DistrictMusterComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DistrictBellCordComponent, GetVerbsEvent<InteractionVerb>>(OnCordVerbs);
        SubscribeLocalEvent<DistrictBellCordComponent, ExaminedEvent>(OnExamineCord);
        SubscribeLocalEvent<DistrictBellCordComponent, StorageAfterOpenEvent>(OnCacheOpened);
        SubscribeLocalEvent<DistrictBellCordComponent, MoveEvent>(OnCacheMoved);
        SubscribeLocalEvent<DistrictBellCordComponent, ComponentShutdown>(OnCordRemoved);
    }

    private void OnHand(EntityUid uid, DistrictMusterComponent alarm, InteractHandEvent args)
    {
        if (args.Handled || !IsInstalled(uid) || !CanWork(args.User, uid))
            return;

        args.Handled = true;
        if (alarm.Spent)
        {
            _popup.PopupEntity(Loc.GetString("district-muster-spent"), uid, args.User);
            return;
        }

        if (alarm.Pending != null || alarm.Hooked)
        {
            Spend(alarm);
            _popup.PopupEntity(Loc.GetString("district-muster-jammed"), uid, args.User);
            return;
        }

        if (_doAfter.IsRunning(alarm.Winding))
        {
            _popup.PopupEntity(Loc.GetString("district-muster-busy"), uid, args.User);
            return;
        }

        Wind(uid, alarm, args.User, uid);
    }

    private void OnCordVerbs(Entity<DistrictBellCordComponent> cache, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !args.CanComplexInteract || args.Hands == null ||
            cache.Comp.Bell is not { } bell || !TryComp<DistrictMusterComponent>(bell, out var alarm) ||
            !CanHook(cache, bell, alarm, args.User))
            return;

        var user = args.User;
        args.Verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("district-muster-hook"),
            Act = () =>
            {
                if (CanHook(cache, bell, alarm, user))
                    Wind(bell, alarm, user, cache);
            },
        });
    }

    private bool CanHook(Entity<DistrictBellCordComponent> cache, EntityUid bell, DistrictMusterComponent alarm, EntityUid user)
    {
        return cache.Comp.Bell == bell && !alarm.Spent && !alarm.Hooked && alarm.Pending == null &&
            !_doAfter.IsRunning(alarm.Winding) && IsInstalled(bell) &&
            TryComp<EntityStorageComponent>(cache, out var storage) && !storage.Open &&
            Transform(cache).ParentUid == Transform(bell).GridUid && CanWork(user, cache);
    }

    private void Wind(EntityUid uid, DistrictMusterComponent alarm, EntityUid user, EntityUid target)
    {
        var wind = new DoAfterArgs(EntityManager, user, alarm.WindTime,
            new DistrictMusterWindEvent(), uid, target: target)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
            AttemptFrequency = AttemptFrequency.EveryTick,
            MultiplyDelay = false,
        };
        if (!_doAfter.TryStartDoAfter(wind, out alarm.Winding))
            alarm.Winding = null;
        alarm.WindingCord = alarm.Winding != null && target != uid;
    }

    private void OnWindAttempt(Entity<DistrictMusterComponent> ent, ref DoAfterAttemptEvent<DistrictMusterWindEvent> args)
    {
        if (!_hands.TryGetActiveHand(args.Event.User, out var hand) || hand.HeldEntity != null)
            args.Cancel();
    }

    private void OnWind(EntityUid uid, DistrictMusterComponent alarm, DistrictMusterWindEvent args)
    {
        if (args.Handled || args.DoAfter.Id != alarm.Winding)
            return;

        alarm.Winding = null;
        alarm.WindingCord = false;
        if (args.Cancelled || alarm.Spent || alarm.Hooked || alarm.Pending != null || args.Target is not { } cache || !IsInstalled(uid))
            return;

        if (cache != uid)
        {
            if (!TryComp<DistrictBellCordComponent>(cache, out var cord) || !CanHook((cache, cord), uid, alarm, args.User))
                return;

            args.Handled = true;
            alarm.Hooked = true;
            _popup.PopupEntity(Loc.GetString("district-muster-hooked"), cache, args.User);
            return;
        }

        if (!CanWork(args.User, uid))
            return;

        args.Handled = true;
        var pending = new CancellationTokenSource();
        alarm.Pending = pending;
        Timer.Spawn(alarm.RingDelay, () => Ring(uid, alarm), pending.Token);
        _popup.PopupEntity(Loc.GetString("district-muster-wound", ("seconds", alarm.RingDelay.TotalSeconds)), uid, args.User);
    }

    private void Ring(EntityUid uid, DistrictMusterComponent alarm)
    {
        if (alarm.Pending == null && !alarm.Hooked)
            return;

        Spend(alarm);
        if (!IsInstalled(uid))
            return;

        _audio.PlayPvs(alarm.Ring, _transform.GetMoverCoordinates(uid));
        _squads.HearAlarm(uid, alarm.Ring);
    }

    private void OnExamineCord(EntityUid uid, DistrictBellCordComponent cord, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !TryComp<DistrictMusterComponent>(cord.Bell, out var alarm) || alarm.Spent ||
            alarm.Pending != null || !TryComp<EntityStorageComponent>(uid, out var storage) || storage.Open)
            return;

        if (!alarm.Hooked)
            args.PushText(Loc.GetString("district-muster-loose"));
        else
            args.PushText(Loc.GetString(Transform(uid).Anchored ? "district-muster-taut-fixed" : "district-muster-taut"));
    }

    private void OnCacheOpened(Entity<DistrictBellCordComponent> cache, ref StorageAfterOpenEvent args)
    {
        if (cache.Comp.Bell is not { } bell || !TryComp<DistrictMusterComponent>(bell, out var alarm))
            return;

        CancelHook(alarm);
        if (alarm.Hooked && Transform(cache).ParentUid == Transform(bell).GridUid)
            Ring(bell, alarm);
    }

    private void OnCacheMoved(Entity<DistrictBellCordComponent> cache, ref MoveEvent args)
    {
        if (cache.Comp.Bell == null ||
            !args.ParentChanged && args.OldPosition.Position.Floored() == args.NewPosition.Position.Floored())
            return;

        CutCord(cache.Comp);
    }

    private void OnCordRemoved(EntityUid uid, DistrictBellCordComponent cord, ComponentShutdown args)
    {
        CutCord(cord);
    }

    private void CutCord(DistrictBellCordComponent cord)
    {
        if (TryComp<DistrictMusterComponent>(cord.Bell, out var alarm))
        {
            CancelHook(alarm);
            if (alarm.Hooked)
                Spend(alarm);
        }
        cord.Bell = null;
    }

    private void CancelHook(DistrictMusterComponent alarm)
    {
        if (alarm.WindingCord && _doAfter.IsRunning(alarm.Winding))
            _doAfter.Cancel(alarm.Winding);
    }

    private void OnExamine(EntityUid uid, DistrictMusterComponent alarm, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        if (alarm.Spent)
            args.PushText(Loc.GetString("district-muster-spent"));
        else if (alarm.Hooked)
            args.PushText(Loc.GetString("district-muster-trip-hint"));
        else if (alarm.Pending != null)
            args.PushText(Loc.GetString("district-muster-stop-hint"));
        else
            args.PushText(Loc.GetString("district-muster-wind-hint", ("seconds", alarm.RingDelay.TotalSeconds)));
    }

    private void OnShutdown(EntityUid uid, DistrictMusterComponent alarm, ComponentShutdown args)
    {
        Spend(alarm);
    }

    private static void Spend(DistrictMusterComponent alarm)
    {
        alarm.Spent = true;
        alarm.Hooked = false;
        if (alarm.Pending is not { } pending)
            return;

        alarm.Pending = null;
        pending.Cancel();
        pending.Dispose();
    }

    private bool IsInstalled(EntityUid uid)
    {
        return !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) && !IsPaused(uid) &&
            Transform(uid) is { Anchored: true, GridUid: not null };
    }

    private bool CanWork(EntityUid user, EntityUid uid)
    {
        return !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) && !IsPaused(uid) &&
            !TerminatingOrDeleted(user) && !EntityManager.IsQueuedForDeletion(user) &&
            _hands.TryGetActiveHand(user, out var hand) && hand.HeldEntity == null &&
            _blocker.CanComplexInteract(user) && _blocker.CanInteract(user, uid) &&
            _interaction.InRangeAndAccessible(user, uid);
    }
}
