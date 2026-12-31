using Content.Server._Mono.GridClaimer;
using Content.Server._Mono.Sector.Control;
using Content.Server._NF.Bank;
using Content.Server.Anomaly;
using Content.Server.Anomaly.Components;
using Content.Server.Popups;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._Mono.Salvage;
using Content.Shared._NF.Bank;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Anomaly.Components;
using Content.Shared.Damage;
using Content.Shared.Emp;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Power.Components;
using Content.Shared.PowerCell;
using Robust.Server.GameObjects;

namespace Content.Server._Mono.Salvage;

public sealed partial class ShipwreckSystem
{
    [Dependency] private StrategicControlSystem _strategic = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private BatterySystem _battery = default!;
    [Dependency] private AnomalySystem _anomalies = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    private const WreckSurveyUiKey SurveyKey = WreckSurveyUiKey.Key;
    private bool _surveysChanged;

    private void InitializeSurveys()
    {
        Subs.BuiEvents<WreckSurveyTerminalComponent>(SurveyKey, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnSurveyOpened);
            subs.Event<WreckSurveyFixRequest>(OnSurveyFix);
        });
        SubscribeLocalEvent<WreckSurveyTerminalComponent, InteractUsingEvent>(OnTurnIn);
        SubscribeLocalEvent<WreckSurveyRecorderComponent, ComponentShutdown>((uid, _, _) => RemoveSurvey(uid));
        SubscribeLocalEvent<WreckSurveyRecorderComponent, AnchorStateChangedEvent>(OnSurveyHardwareChanged);
        SubscribeLocalEvent<WreckSurveyRecorderComponent, EntParentChangedMessage>(OnSurveyHardwareChanged);
        SubscribeLocalEvent<WreckSurveySourceComponent, AnchorStateChangedEvent>(OnSurveyHardwareChanged);
        SubscribeLocalEvent<WreckSurveySourceComponent, EntParentChangedMessage>(OnSurveyHardwareChanged);
        SubscribeLocalEvent<ClaimableGridComponent, GridClaimChangedEvent>((_, _, _) => _surveysChanged = true);
        SubscribeLocalEvent<ShuttleDeedComponent, ComponentStartup>((uid, _, _) => EndGridSurvey(uid));
        SubscribeLocalEvent<ShipOwnershipComponent, ComponentInit>((uid, _, _) => EndGridSurvey(uid));
        SubscribeLocalEvent<AnomalySupercriticalComponent, ComponentStartup>((uid, _, _) => EndSourceSurvey(uid));
        SubscribeLocalEvent<AnomalyShutdownEvent>(OnSourceShutdown);
        SubscribeLocalEvent<WreckSurveyRecorderComponent, ExaminedEvent>(OnRecorderExamined);
        SubscribeLocalEvent<WreckSurveyRecorderComponent, InteractHandEvent>(OnRecorderHand);
        SubscribeLocalEvent<WreckSurveyRecorderComponent, InteractUsingEvent>(OnRecorderUsed);
        SubscribeLocalEvent<WreckSurveyRecordComponent, ExaminedEvent>(OnRecordExamined);
    }

    private void OnSurveyHardwareChanged<T, TEvent>(Entity<T> ent, ref TEvent args) where T : IComponent
    {
        _surveysChanged = true;
    }

    private bool RemoveSurvey(EntityUid recorder)
    {
        if (!_sites.Remove(recorder, out var site))
            return false;

        _surveysChanged = true;
        if (site.Source is { } source && !TerminatingOrDeleted(source))
            _anomalies.EndSurvey(source);
        return true;
    }

    public void EndGridSurvey(EntityUid grid)
    {
        foreach (var (recorder, site) in _sites)
        {
            if (site.Grid != grid)
                continue;

            RemoveSurvey(recorder);
            return;
        }
    }

    private void OnSourceShutdown(ref AnomalyShutdownEvent args) => EndSourceSurvey(args.Anomaly);

    private void EndSourceSurvey(EntityUid source)
    {
        foreach (var (recorder, site) in _sites)
        {
            if (site.Source?.Owner != source)
                continue;

            RemoveSurvey(recorder);
            return;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (!_surveysChanged)
            return;

        foreach (var (recorder, site) in _sites)
        {
            if (!IsSurveyIntact(recorder, site))
                RemoveSurvey(recorder);
        }

        _surveysChanged = false;
        var terminals = EntityQueryEnumerator<WreckSurveyTerminalComponent, UserInterfaceComponent>();
        while (terminals.MoveNext(out var uid, out _, out var ui))
        {
            if (_ui.IsUiOpen((uid, ui), SurveyKey))
                _ui.SetUiState((uid, ui), SurveyKey, new WreckSurveyState(GetLeads(uid)));
        }
    }

    private bool IsSurveyTerminal(EntityUid uid, EntityUid user) => !TerminatingOrDeleted(uid) &&
        TryComp<StrategicMachineComponent>(uid, out var machine) && _strategic.MachineInService((uid, machine), user);

    private bool IsLiveSite(EntityUid recorder, SurveySite site) =>
        TryComp<ClaimableGridComponent>(site.Grid, out var claim) && !claim.Claimed && IsSurveyIntact(recorder, site);

    private bool IsSurveyIntact(EntityUid recorder, SurveySite site) =>
        !HasComp<ShuttleDeedComponent>(site.Grid) && !HasComp<ShipOwnershipComponent>(site.Grid) &&
        !TerminatingOrDeleted(site.Grid) && !EntityManager.IsQueuedForDeletion(site.Grid) &&
        OnDeck(recorder, site.Grid) && (site.Source is not { } source ||
            OnDeck(source, site.Grid) && !source.Comp.Deleted && !HasComp<AnomalySupercriticalComponent>(source));

    private bool OnDeck(EntityUid uid, EntityUid grid) => !TerminatingOrDeleted(uid) &&
        !EntityManager.IsQueuedForDeletion(uid) && Transform(uid) is { Anchored: true } transform && transform.ParentUid == grid;

    private void OnSurveyOpened(Entity<WreckSurveyTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!IsSurveyTerminal(ent, args.Actor))
        {
            _ui.CloseUi(ent.Owner, SurveyKey, args.Actor);
            return;
        }

        _ui.SetUiState(ent.Owner, SurveyKey, new WreckSurveyState(GetLeads(ent)));
    }

    private List<WreckSurveyLead> GetLeads(EntityUid terminal)
    {
        var leads = new List<WreckSurveyLead>(_sites.Count);
        var map = Transform(terminal).MapID;
        foreach (var (recorder, site) in _sites)
        {
            if (!IsLiveSite(recorder, site) || Transform(recorder).MapID != map)
                continue;

            leads.Add(new WreckSurveyLead(GetNetEntity(recorder), site.Plan.Hull.Name, Name(site.Grid),
                _transform.GetWorldPosition(recorder), site.Plan.Reward, site.Source != null));
        }
        leads.Sort((a, b) => a.Position.LengthSquared().CompareTo(b.Position.LengthSquared()));
        return leads;
    }

    private void OnSurveyFix(Entity<WreckSurveyTerminalComponent> ent, ref WreckSurveyFixRequest args)
    {
        if (!IsSurveyTerminal(ent, args.Actor))
            return;

        var leads = GetLeads(ent);
        foreach (var lead in leads)
        {
            if (lead.Recorder != args.Recorder)
                continue;

            _popup.PopupEntity(Loc.GetString("wreck-survey-fix", ("signal", lead.Signal), ("hull", lead.Hull),
                ("sector", lead.Sector), ("coords", lead.Coordinates)), args.Actor, args.Actor);
            return;
        }
        _ui.SetUiState(ent.Owner, SurveyKey, new WreckSurveyState(leads));
        _popup.PopupEntity(Loc.GetString("wreck-survey-lost"), ent, args.Actor);
    }

    private bool NeedsRepair(EntityUid uid) => TryComp<DamageableComponent>(uid, out var damage) && damage.TotalDamage > 0;

    private string RecorderStatus(EntityUid uid)
    {
        if (!_sites.TryGetValue(uid, out var site) || !IsLiveSite(uid, site))
            return "wreck-survey-empty";

        if (site.Source != null)
            return "wreck-survey-upload";

        return NeedsRepair(uid) ? "wreck-survey-damaged" : "wreck-survey-cell";
    }

    private void OnRecorderHand(Entity<WreckSurveyRecorderComponent> ent, ref InteractHandEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        _popup.PopupEntity(Loc.GetString(RecorderStatus(ent)), ent, args.User);
    }

    private void OnRecorderExamined(Entity<WreckSurveyRecorderComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange)
            args.PushMarkup(Loc.GetString(RecorderStatus(ent)));
    }

    private void OnRecorderUsed(Entity<WreckSurveyRecorderComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !HasComp<PowerCellComponent>(args.Used) && !HasComp<AnomalyScannerComponent>(args.Used) ||
            !_hands.IsHolding(args.User, args.Used))
            return;

        args.Handled = true;
        if (!_sites.TryGetValue(ent, out var site) || !IsLiveSite(ent, site) || NeedsRepair(ent))
        {
            _popup.PopupEntity(Loc.GetString(RecorderStatus(ent)), ent, args.User);
            return;
        }

        WreckSurveyReading? reading = null;
        BatteryComponent? battery = null;
        if (site.Source is { } source)
        {
            if (!_anomalies.TryReadSurvey(args.Used, source, out reading))
            {
                _popup.PopupEntity(Loc.GetString("wreck-survey-mismatch"), ent, args.User);
                return;
            }
        }
        else if (!HasComp<PowerCellComponent>(args.Used) || HasComp<EmpDisabledComponent>(args.Used) ||
                 TryComp<RiggableComponent>(args.Used, out var rig) && rig.IsRigged ||
                 !TryComp(args.Used, out battery) || battery.CurrentCharge < ent.Comp.Charge)
        {
            _popup.PopupEntity(Loc.GetString("wreck-survey-no-charge"), ent, args.User);
            return;
        }

        if (!_hands.TryGetEmptyHand(args.User, out var hand))
        {
            _popup.PopupEntity(Loc.GetString("wreck-survey-free-hand"), ent, args.User);
            return;
        }

        var disk = SpawnAttachedTo(site.Plan.Settings.Record, Transform(ent).Coordinates);
        if (!_hands.TryPickup(args.User, disk, hand))
        {
            Del(disk);
            _popup.PopupEntity(Loc.GetString("wreck-survey-free-hand"), ent, args.User);
            return;
        }

        if (battery != null && !_battery.TryUseCharge(args.Used, ent.Comp.Charge, battery))
        {
            Del(disk);
            _popup.PopupEntity(Loc.GetString("wreck-survey-no-charge"), ent, args.User);
            return;
        }

        if (!RemoveSurvey(ent))
        {
            Del(disk);
            return;
        }

        var record = Comp<WreckSurveyRecordComponent>(disk);
        record.Original = disk;
        record.Reward = site.Plan.Reward;
        record.Hull = site.Plan.Hull.Name;
        record.Reading = reading;
        _popup.PopupEntity(Loc.GetString("wreck-survey-export"), ent, args.User);
    }

    private void OnRecordExamined(Entity<WreckSurveyRecordComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        if (ent.Comp.Original != ent.Owner)
        {
            args.PushMarkup(Loc.GetString("wreck-survey-invalid"));
            return;
        }

        if (ent.Comp.Reading is { } reading)
        {
            args.PushMarkup(Loc.GetString("wreck-survey-reading", ("hull", ent.Comp.Hull),
                ("baseline", reading.Baseline.ToString("P1")), ("pulse", reading.GrowthPulse.ToString("P1")),
                ("stability", reading.Stability.ToString("P1"))));
        }
        else
            args.PushMarkup(Loc.GetString("wreck-survey-flight-log", ("hull", ent.Comp.Hull)));
        args.PushMarkup(Loc.GetString("wreck-survey-return", ("reward", BankSystemExtensions.ToSpesoString(ent.Comp.Reward))));
    }

    private void OnTurnIn(Entity<WreckSurveyTerminalComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<WreckSurveyRecordComponent>(args.Used, out var record) || !IsSurveyTerminal(ent, args.User))
            return;

        args.Handled = true;
        if (record.Original != args.Used)
        {
            _popup.PopupEntity(Loc.GetString("wreck-survey-invalid"), ent, args.User);
            return;
        }

        if (!record.Redeeming && _hands.IsHolding(args.User, args.Used))
            RedeemRecord(ent, args.User, (args.Used, record));
    }

    private async void RedeemRecord(EntityUid terminal, EntityUid user, Entity<WreckSurveyRecordComponent> disk)
    {
        disk.Comp.Redeeming = true;
        try
        {
            var paid = await _bank.TryDepositAsync(user, disk.Comp.Reward, () =>
                IsSurveyTerminal(terminal, user) && !disk.Comp.Deleted && !EntityManager.IsQueuedForDeletion(disk) &&
                disk.Comp.Original == disk.Owner && _hands.IsHolding(user, disk.Owner) &&
                _interaction.InRangeUnobstructed(user, terminal));
            if (!paid)
            {
                if (!TerminatingOrDeleted(user))
                    _popup.PopupEntity(Loc.GetString("wreck-survey-bank-failed"), user, user);
                return;
            }

            disk.Comp.Original = EntityUid.Invalid;
            QueueDel(disk);
            _popup.PopupEntity(Loc.GetString("wreck-survey-paid", ("reward", BankSystemExtensions.ToSpesoString(disk.Comp.Reward))), user, user);
        }
        finally
        {
            disk.Comp.Redeeming = false;
        }
    }
}
