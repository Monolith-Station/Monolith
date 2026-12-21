using Content.Server.Popups;
using Content.Server.Power.Components;
using Content.Shared._Mono.Maintenance;
using Content.Shared.ActionBlocker;
using Content.Shared.Examine;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Tools.Systems;
using Content.Shared.Power.EntitySystems;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Maintenance;

public sealed partial class MachineMaintenanceSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    private const MachineMaintenanceUiKey Key = MachineMaintenanceUiKey.Key;
    private static readonly AudioParams Feedback = AudioParams.Default.WithVolume(-7f).WithMaxDistance(5f);
    private static readonly AudioParams RepairAlert = AudioParams.Default.WithVolume(-4f).WithMaxDistance(12f);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MachineMaintenanceComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MachineMaintenanceComponent, GetVerbsEvent<ActivationVerb>>(OnGetVerbs);
        Subs.BuiEvents<MachineMaintenanceComponent>(Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<BoundUIClosedEvent>(OnClosed);
            subs.Event<MachineMaintenancePressMessage>(OnPress);
        });
    }

    private void OnGetVerbs(Entity<MachineMaintenanceComponent> ent, ref GetVerbsEvent<ActivationVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !_blocker.CanComplexInteract(args.User) ||
            !_ui.HasUi(ent.Owner, Key) ||
            TryComp<ActivatableUIComponent>(ent, out var primary) && Equals(primary.Key, Key))
            return;

        var user = args.User;
        args.Verbs.Add(new ActivationVerb
        {
            Text = Loc.GetString("machine-maintenance-title"),
            Act = () =>
            {
                if (!_ui.IsUiOpen(ent.Owner, Key))
                    _ui.TryOpenUi(ent.Owner, Key, user);
            },
        });
    }

    public bool HasPower(EntityUid uid)
    {
        return _power.IsPowered(uid) &&
               (!TryComp(uid, out PowerConsumerComponent? consumer) || consumer.ReceivedPower >= consumer.DrawRate);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<MachineMaintenanceComponent>();
        while (query.MoveNext(out var uid, out var machine))
        {
            if (!machine.WearOnUse && !machine.Due && HasPower(uid))
                RecordRuntime(uid, frameTime, machine);

            if (machine.Due && machine.RepairAlertInterval > 0)
            {
                machine.RepairAlertElapsed += frameTime;
                if (machine.RepairAlertElapsed >= machine.RepairAlertInterval)
                {
                    machine.RepairAlertElapsed = 0;
                    _audio.PlayPvs(machine.RepairAlertSound, uid, RepairAlert);
                }
            }

            if (machine.Operator is { } actor &&
                (!_ui.TryGetUiState<MachineMaintenanceState>(uid, Key, out var state) ||
                 state.Condition != machine.Condition || state.MinutesLeft != machine.MinutesLeft ||
                 state.HasWrench != HasWrench(actor)))
                RefreshPanel((uid, machine));
        }
    }

    public void RecordRuntime(EntityUid uid, float seconds, MachineMaintenanceComponent? machine = null)
    {
        if (!Resolve(uid, ref machine, false) || machine.Due || seconds <= 0)
            return;

        if (machine.CurrentInterval == null && machine.ServiceIntervalVariance > 0)
        {
            var variance = _random.NextFloat(-machine.ServiceIntervalVariance, machine.ServiceIntervalVariance);
            var interval = machine.ServiceInterval + variance;
            machine.CurrentInterval = machine.WearOnUse
                ? Math.Max(1, MathF.Round(interval / seconds)) * seconds
                : Math.Max(1, interval);
        }

        machine.Runtime = Math.Min(machine.Interval, machine.Runtime + seconds);
        if (machine.Due)
        {
            if (TryComp(uid, out ApcPowerReceiverComponent? receiver))
                _power.SetPowerDisabled(uid, true, receiver);

            _audio.PlayPvs(machine.ShutdownSound, uid, Feedback);
        }
    }

    private void OnExamined(Entity<MachineMaintenanceComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(ent.Comp.Due
            ? Loc.GetString("machine-maintenance-stopped")
            : Loc.GetString("machine-maintenance-condition", ("percent", ent.Comp.Condition)));
    }

    private bool HasWrench(EntityUid actor)
    {
        return _hands.TryGetActiveItem(actor, out var item) && _tools.HasQuality(item.Value, "Anchoring");
    }

    private void OnOpened(Entity<MachineMaintenanceComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (ent.Comp.Operator is { } current && current != args.Actor && _ui.IsUiOpen(ent.Owner, Key, current))
        {
            _ui.CloseUi(ent.Owner, Key, args.Actor);
            return;
        }

        ent.Comp.Operator = args.Actor;
        RefreshPanel(ent);
    }

    private void RefreshPanel(Entity<MachineMaintenanceComponent> ent)
    {
        var condition = ent.Comp.Condition;
        var required = condition switch { 0 => 5, <= 50 => 4, _ => 3 };
        if (condition >= 100)
            ent.Comp.Sweep = null;
        else if (ent.Comp.Sweep is { } sweep)
            ent.Comp.Sweep = sweep with { Required = required };
        else
        {
            NextSweep(ent, 0, required, MaintenanceResult.Ready);
            return;
        }

        UpdateUi(ent);
    }

    private void OnClosed(Entity<MachineMaintenanceComponent> ent, ref BoundUIClosedEvent args)
    {
        if (ent.Comp.Operator != args.Actor)
            return;

        ent.Comp.Operator = null;
        ent.Comp.Sweep = null;
    }

    private void NextSweep(Entity<MachineMaintenanceComponent> ent, int hits, int required, MaintenanceResult result, float? stop = null)
    {
        var delay = result == MaintenanceResult.Hit ? 0.45 : 0.8;
        var reverse = _random.Prob(0.5f);
        var target = _random.NextFloat(0.34f, 0.86f);
        ent.Comp.Sweep = new MaintenanceSweep(
            _timing.CurTime + TimeSpan.FromSeconds(delay),
            reverse ? 1 - target : target,
            _random.NextFloat(1.45f, 1.95f) - hits * 0.08f,
            reverse,
            hits,
            required,
            result);
        UpdateUi(ent, stop);
    }

    private void UpdateUi(Entity<MachineMaintenanceComponent> ent, float? stop = null)
    {
        _ui.SetUiState(ent.Owner, Key, new MachineMaintenanceState
        {
            Condition = ent.Comp.Condition,
            MinutesLeft = ent.Comp.MinutesLeft,
            HasWrench = ent.Comp.Operator is { } actor && HasWrench(actor),
            Sweep = ent.Comp.Sweep,
            Stop = stop,
        });
    }

    private void OnPress(Entity<MachineMaintenanceComponent> ent, ref MachineMaintenancePressMessage args)
    {
        if (ent.Comp.Sweep is not { } sweep || args.Start != sweep.Start || _timing.CurTime < sweep.Start ||
            ent.Comp.Condition >= 100 || ent.Comp.Operator != args.Actor ||
            !_ui.IsUiOpen(ent.Owner, Key, args.Actor) || !HasWrench(args.Actor))
            return;

        var result = sweep.Evaluate(_timing.CurTime);
        var hit = result == MaintenanceResult.Hit;
        var hits = Math.Max(0, sweep.Hits + (hit ? 1 : -1));
        if (hits < sweep.Required)
        {
            var sound = hit ? ent.Comp.WrenchSound : ent.Comp.MissSound;
            _audio.PlayPvs(sound, ent.Owner, Feedback);
            NextSweep(ent, hits, sweep.Required, result, sweep.Cursor(_timing.CurTime, out _));
            return;
        }

        if (ent.Comp.Due && TryComp(ent.Owner, out ApcPowerReceiverComponent? receiver))
            _power.SetPowerDisabled(ent.Owner, false, receiver);

        ent.Comp.Runtime = 0;
        ent.Comp.RepairAlertElapsed = 0;
        ent.Comp.CurrentInterval = null;
        ent.Comp.Sweep = null;
        UpdateUi(ent);
        _audio.PlayPvs(ent.Comp.CompleteSound, ent.Owner, Feedback);
        _popup.PopupEntity(Loc.GetString("machine-maintenance-complete"), ent.Owner, args.Actor);
    }
}
