using System.Threading;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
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
    public CancellationTokenSource? Pending;
    public bool Spent;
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
        SubscribeLocalEvent<DistrictMusterComponent, DistrictMusterWindEvent>(OnWind);
        SubscribeLocalEvent<DistrictMusterComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<DistrictMusterComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnHand(EntityUid uid, DistrictMusterComponent alarm, InteractHandEvent args)
    {
        if (args.Handled || !CanWork(args.User, uid))
            return;

        args.Handled = true;
        if (alarm.Spent)
        {
            _popup.PopupEntity(Loc.GetString("district-muster-spent"), uid, args.User);
            return;
        }

        if (alarm.Pending != null)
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

        var wind = new DoAfterArgs(EntityManager, args.User, alarm.WindTime,
            new DistrictMusterWindEvent(), uid, target: uid)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
            MultiplyDelay = false,
        };
        if (!_doAfter.TryStartDoAfter(wind, out alarm.Winding))
            alarm.Winding = null;
    }

    private void OnWind(EntityUid uid, DistrictMusterComponent alarm, DistrictMusterWindEvent args)
    {
        if (args.Handled || args.DoAfter.Id != alarm.Winding)
            return;

        alarm.Winding = null;
        if (args.Cancelled || alarm.Spent || alarm.Pending != null || !CanWork(args.User, uid))
            return;

        args.Handled = true;
        var pending = new CancellationTokenSource();
        alarm.Pending = pending;
        Timer.Spawn(alarm.RingDelay, () => Ring(uid, alarm), pending.Token);
        _popup.PopupEntity(Loc.GetString("district-muster-wound", ("seconds", alarm.RingDelay.TotalSeconds)), uid, args.User);
    }

    private void Ring(EntityUid uid, DistrictMusterComponent alarm)
    {
        if (alarm.Pending == null)
            return;

        Spend(alarm);
        if (!IsInstalled(uid))
            return;

        _audio.PlayPvs(alarm.Ring, _transform.GetMoverCoordinates(uid));
        _squads.HearAlarm(uid, alarm.Ring);
    }

    private void OnExamine(EntityUid uid, DistrictMusterComponent alarm, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        if (alarm.Spent)
            args.PushText(Loc.GetString("district-muster-spent"));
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
        return IsInstalled(uid) && !TerminatingOrDeleted(user) && !EntityManager.IsQueuedForDeletion(user) &&
            _hands.TryGetActiveHand(user, out var hand) && hand.HeldEntity == null &&
            _blocker.CanComplexInteract(user) && _blocker.CanInteract(user, uid) &&
            _interaction.InRangeAndAccessible(user, uid);
    }
}
