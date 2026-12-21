using Content.Server.Popups;
using Content.Server.Power.Components;
using Content.Shared._Mono.Maintenance;
using Content.Shared.ActionBlocker;
using Content.Shared.Examine;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Content.Shared.Hands;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Content.Shared.Power.EntitySystems;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Maintenance;

public sealed partial class MachineMaintenanceSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    private Dictionary<EntityUid, EntityUid> _operators = new();
    private (EntityUid Machine, EntityUid Actor)? _verbOpening;
    private uint _revision;

    private const MachineMaintenanceUiKey Key = MachineMaintenanceUiKey.Key;
    private static readonly AudioParams Feedback = AudioParams.Default.WithVolume(-7f).WithMaxDistance(5f);
    private static readonly AudioParams RepairAlert = AudioParams.Default.WithVolume(-4f).WithMaxDistance(12f);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MachineMaintenanceComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MachineMaintenanceComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PlayerDetachedEvent>(OnDetached);
        SubscribeLocalEvent<ToolComponent, HandDeselectedEvent>((uid, _, args) => ReleaseWrench(uid, args.User));
        SubscribeLocalEvent<ActorComponent, DidUnequipHandEvent>((uid, _, args) => ReleaseWrench(args.Unequipped, uid));
        SubscribeLocalEvent<MachineMaintenanceComponent, GetVerbsEvent<ActivationVerb>>(OnGetVerbs);
        Subs.BuiEvents<MachineMaintenanceComponent>(Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<BoundUIClosedEvent>(OnClosed);
            subs.Event<MachineMaintenanceReadyMessage>(OnReady);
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
                if (_ui.IsUiOpen(ent.Owner, Key))
                    return;

                _verbOpening = (ent.Owner, user);
                try
                {
                    _ui.TryOpenUi(ent.Owner, Key, user);
                }
                finally
                {
                    _verbOpening = null;
                }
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

            if (machine.Due && TryComp(uid, out ApcPowerReceiverComponent? receiver) && !receiver.PowerDisabled)
                _power.SetPowerDisabled(uid, true, receiver);

            if (machine.Due && machine.RepairAlertInterval > 0)
            {
                machine.RepairAlertElapsed += frameTime;
                if (machine.RepairAlertElapsed >= machine.RepairAlertInterval)
                {
                    machine.RepairAlertElapsed = 0;
                    _audio.PlayPvs(machine.RepairAlertSound, uid, RepairAlert);
                }
            }

            if (machine.Service is { } service)
                UpdateService((uid, machine), service, frameTime);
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

    private bool Live(EntityUid uid)
        => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) && !IsPaused(uid);

    private bool CanOperate(EntityUid machine, MaintenanceService service)
    {
        var actor = service.Actor;
        return Live(machine) && Live(actor) && service.Session.Status == SessionStatus.InGame &&
               service.Session.AttachedEntity == actor && TryComp<ActorComponent>(actor, out var user) &&
               ReferenceEquals(user.PlayerSession, service.Session) && _ui.IsUiOpen(machine, Key, actor) &&
               TryComp<ActivatableUIComponent>(machine, out var active) &&
               (active.CurrentSingleUser == actor || active.CurrentSingleUser == null && !Equals(active.Key, Key)) &&
               _blocker.CanComplexInteract(actor) && _blocker.CanInteract(actor, machine) &&
               _interaction.InRangeAndAccessible(actor, machine);
    }

    private EntityUid? ActiveWrench(EntityUid actor)
    {
        if (!_hands.TryGetActiveItem(actor, out var item) || !Live(item.Value) ||
            !_tools.HasQuality(item.Value, "Anchoring") || !_blocker.CanUseHeldEntity(actor, item.Value))
            return null;

        return item.Value;
    }

    private void ReleaseWrench(EntityUid tool, EntityUid actor)
    {
        if (_operators.TryGetValue(actor, out var uid) && TryComp<MachineMaintenanceComponent>(uid, out var machine) &&
            machine.Service is { } service && service.Actor == actor && service.Wrench == tool)
            StopSweep(service);
    }

    private static void StopSweep(MaintenanceService service)
    {
        service.Wrench = null;
        service.Sweep = null;
        service.Result = MaintenanceResult.Ready;
        service.Recent.Clear();
    }

    private void OnOpened(Entity<MachineMaintenanceComponent> ent, ref BoundUIOpenedEvent args)
    {
        var actor = args.Actor;
        if (ent.Comp.Service is { } current && _ui.IsUiOpen(ent.Owner, Key, current.Actor))
        {
            if (current.Actor != actor)
                _ui.CloseUi(ent.Owner, Key, actor);
            return;
        }

        if (!TryComp<ActorComponent>(actor, out var user) ||
            !TryComp<ActivatableUIComponent>(ent, out var active) ||
            !Equals(active.Key, Key) && _verbOpening != (ent.Owner, actor))
        {
            _ui.CloseUi(ent.Owner, Key, actor);
            return;
        }

        var rules = _prototypes.Index<MachineMaintenancePrototype>(MachineMaintenancePrototype.Standard);
        var service = new MaintenanceService(actor, user.PlayerSession, rules);
        if (!CanOperate(ent.Owner, service))
        {
            _ui.CloseUi(ent.Owner, Key, actor);
            return;
        }

        if (_operators.TryGetValue(actor, out var other) && other != ent.Owner)
            _ui.CloseUi(other, Key, actor);

        _operators[actor] = ent.Owner;
        ent.Comp.Service = service;
        service.OpenRevision = ++_revision;
        _ui.SetUiState(ent.Owner, Key, new MachineMaintenanceOpenState(service.OpenRevision));
    }

    private void OnReady(Entity<MachineMaintenanceComponent> ent, ref MachineMaintenanceReadyMessage args)
    {
        if (ent.Comp.Service is { } service && service.Actor == args.Actor && service.OpenRevision == args.Revision)
            service.WindowOpen = true;
    }

    private void OnDetached(PlayerDetachedEvent args)
    {
        if (_operators.TryGetValue(args.Entity, out var machine))
            _ui.CloseUi(machine, Key, args.Entity);
    }

    private void OnClosed(Entity<MachineMaintenanceComponent> ent, ref BoundUIClosedEvent args)
    {
        if (ent.Comp.Service?.Actor == args.Actor)
            EndService(ent);
    }

    private void OnShutdown(Entity<MachineMaintenanceComponent> ent, ref ComponentShutdown args)
        => EndService(ent);

    private void EndService(Entity<MachineMaintenanceComponent> ent)
    {
        if (ent.Comp.Service is not { } service)
            return;

        if (_operators.TryGetValue(service.Actor, out var machine) && machine == ent.Owner)
            _operators.Remove(service.Actor);
        ent.Comp.Service = null;
        if (!TerminatingOrDeleted(ent.Owner))
            _ui.SetUiState(ent.Owner, Key, null);
    }

    private void UpdateService(Entity<MachineMaintenanceComponent> ent, MaintenanceService service, float seconds)
    {
        if (!CanOperate(ent.Owner, service))
        {
            EndService(ent);
            _ui.CloseUi(ent.Owner, Key, service.Actor);
            return;
        }

        if (!service.WindowOpen)
            return;

        var tool = ent.Comp.Condition < 100 ? ActiveWrench(service.Actor) : null;
        if (tool != service.Wrench)
            StopSweep(service);

        if (tool != null)
        {
            if (service.Sweep == null)
            {
                service.Wrench = tool;
                StartSweep(service, MaintenanceResult.Ready, 1);
                if (!service.StartSoundPlayed)
                {
                    service.StartSoundPlayed = true;
                    _audio.PlayPvs(service.Rules.StartSound, ent.Owner);
                }
            }
            else if (seconds > 0 && Repair(ent, service, seconds / service.Rules.RepairSeconds))
                return;
        }

        UpdateUi(ent, service);
    }

    private void StartSweep(MaintenanceService service, MaintenanceResult result, double phase)
    {
        var rules = service.Rules;
        var delay = result switch
        {
            MaintenanceResult.Hit => rules.HitDelay,
            MaintenanceResult.Ready => rules.StartDelay,
            _ => rules.MissDelay,
        };
        service.Result = result;
        service.Recent.Clear();
        service.Sweep = new MaintenanceSweep(_timing.RealTime + delay, phase, rules.SweepSeconds, rules.MaxInputAge * 2);
    }

    private void UpdateUi(Entity<MachineMaintenanceComponent> ent, MaintenanceService service)
    {
        var now = _timing.RealTime;
        var condition = ent.Comp.Condition;
        var minutes = ent.Comp.MinutesLeft;
        var rules = service.Rules;
        if (service.Last is { } last && last.Sweep == service.Sweep && last.Offline == ent.Comp.Due)
        {
            if (now - service.Published < rules.RefreshInterval ||
                last.Condition == condition && last.MinutesLeft == minutes)
                return;

            if (service.Sweep != null)
            {
                while (service.Recent.TryPeek(out var old) && now - old.Until > rules.MaxInputAge * 2)
                    service.Recent.Dequeue();
                service.Recent.Enqueue((last, service.Published, now));
            }
        }
        else
            service.Recent.Clear();

        service.Published = now;
        service.Last = new MachineMaintenanceState
        {
            Revision = ++_revision,
            Condition = condition,
            MinutesLeft = minutes,
            Offline = ent.Comp.Due,
            Fill = rules.MinimumFill + (1 - rules.MinimumFill) * condition / 100f,
            Sweep = service.Sweep,
            Result = service.Result,
        };
        _ui.ServerSendUiMessage(ent.Owner, Key, service.Last, service.Actor);
    }

    private static bool TryGetFill(MaintenanceService service, MachineMaintenancePressMessage press, TimeSpan now, out float fill)
    {
        fill = default;
        var rules = service.Rules;
        var tolerance = rules.InputGrace + TimeSpan.FromMilliseconds(Math.Max(0, (int) service.Session.Ping) * 0.5);
        if (tolerance > rules.MaxInputAge)
            tolerance = rules.MaxInputAge;
        if (service.Sweep is not { } sweep || press.Sample < sweep.Start || press.Sample > now || now - press.Sample > tolerance)
            return false;

        if (service.Last is { } last && last.Revision == press.Revision && press.Sample >= service.Published)
        {
            fill = last.Fill;
            return true;
        }

        foreach (var (state, from, until) in service.Recent)
        {
            if (state.Revision == press.Revision && press.Sample >= from && press.Sample <= until + tolerance)
            {
                fill = state.Fill;
                return true;
            }
        }
        return false;
    }

    private void OnPress(Entity<MachineMaintenanceComponent> ent, ref MachineMaintenancePressMessage args)
    {
        if (ent.Comp.Service is not { WindowOpen: true, Sweep: { } sweep, Wrench: { } tool } service ||
            service.Actor != args.Actor || ent.Comp.Condition >= 100 ||
            !TryGetFill(service, args, _timing.RealTime, out var fill) || !CanOperate(ent.Owner, service) ||
            ActiveWrench(args.Actor) != tool)
            return;

        var result = sweep.Evaluate(args.Sample, fill);
        StartSweep(service, result, sweep.PhaseAt(args.Sample));
        var hit = result == MaintenanceResult.Hit;
        if (hit && Repair(ent, service, service.Rules.HitFraction))
            return;

        _audio.PlayPvs(hit ? ent.Comp.WrenchSound : ent.Comp.MissSound, ent.Owner, Feedback);
        UpdateUi(ent, service);
    }

    private bool Repair(Entity<MachineMaintenanceComponent> ent, MaintenanceService service, float fraction)
    {
        var machine = ent.Comp;
        var offline = machine.Due;
        machine.PartialRepair = true;
        var amount = machine.Interval * fraction;
        if (offline)
        {
            machine.OfflineRestored += amount;
            if (machine.OfflineRestored < machine.Interval)
                return false;
        }
        else
        {
            machine.Runtime = Math.Max(0, machine.Runtime - amount);
            if (machine.Runtime > 0)
                return false;
        }

        EndService(ent);
        machine.Runtime = 0;
        machine.OfflineRestored = 0;
        machine.PartialRepair = false;
        machine.RepairAlertElapsed = 0;
        machine.CurrentInterval = null;
        if (offline && TryComp(ent.Owner, out ApcPowerReceiverComponent? receiver))
            _power.SetPowerDisabled(ent.Owner, false, receiver);

        _ui.CloseUi(ent.Owner, Key, service.Actor);
        _audio.PlayPvs(machine.CompleteSound, ent.Owner, Feedback);
        _popup.PopupEntity(Loc.GetString("machine-maintenance-complete"), ent.Owner, service.Actor);
        return true;
    }
}
