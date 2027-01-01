using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reaction;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.UserInterface;

namespace Content.Server._Mono.Plumbing;

public sealed partial class PlumbingSystem
{
    private void InitializeControls()
    {
        SubscribeLocalEvent<PlumbingDeviceComponent, BoundUIOpenedEvent>(OnOpen);
        SubscribeLocalEvent<PlumbingReactorComponent, SolutionRelayEvent<ReactionAttemptEvent>>(OnReactorAttempt);
        SubscribeLocalEvent<PlumbingReactorComponent, SolutionContainerOverflowEvent>(OnReactorOverflow);
        Subs.BuiEvents<PlumbingReactorComponent>(PlumbingReactorUiKey.Key, subs =>
        {
            subs.Event<PlumbingReactorToggleMessage>(ToggleReactor);
            subs.Event<PlumbingReactorSetTemperatureMessage>(SetTemperature);
            subs.Event<PlumbingReactorSetTargetMessage>(SetTarget);
            subs.Event<PlumbingReactorRemoveTargetMessage>(RemoveTarget);
            subs.Event<PlumbingReactorClearTargetsMessage>(ClearTargets);
        });
        Subs.BuiEvents<PlumbingFilterComponent>(PlumbingFilterUiKey.Key, subs =>
        {
            subs.Event<PlumbingFilterToggleMessage>(ToggleFilter);
            subs.Event<PlumbingFilterAddReagentMessage>(AddFilter);
            subs.Event<PlumbingFilterRemoveReagentMessage>(RemoveFilter);
            subs.Event<PlumbingFilterClearMessage>(ClearFilter);
        });
        Subs.BuiEvents<PlumbingPillPressComponent>(PlumbingPillPressUiKey.Key, subs =>
        {
            subs.Event<PlumbingPillPressToggleMessage>(TogglePress);
            subs.Event<PlumbingPillPressSetDosageMessage>(SetDose);
            subs.Event<PlumbingPillPressSetOutputModeMessage>(SetOutput);
            subs.Event<PlumbingPillPressSetPillTypeMessage>(SetPill);
            subs.Event<PlumbingPillPressSetMixingMessage>(SetMixing);
            subs.Event<PlumbingPillPressSetInletRatioMessage>(SetRatio);
        });
        Subs.BuiEvents<PlumbingSynthesizerComponent>(PlumbingSynthesizerUiKey.Key, subs =>
        {
            subs.Event<PlumbingSynthesizerToggleMessage>(ToggleSynthesizer);
            subs.Event<PlumbingSynthesizerSelectReagentMessage>(SelectReagent);
        });
    }

    private void OnOpen(Entity<PlumbingDeviceComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (args.UiKey is PlumbingFilterUiKey or PlumbingReactorUiKey or PlumbingPillPressUiKey or PlumbingSynthesizerUiKey or PlumbingSmartDispenserUiKey)
            UpdateUi(ent);
    }

    private void Changed(EntityUid uid)
    {
        if (TryComp<PlumbingReactorComponent>(uid, out var reactor))
            reactor.Stalled = false;
        if (TryComp<PlumbingDeviceComponent>(uid, out var device) && device.ClickSound != null)
            _audio.PlayPvs(device.ClickSound, uid);
        QueueUi(uid);
    }

    private void ToggleReactor(Entity<PlumbingReactorComponent> ent, ref PlumbingReactorToggleMessage args)
    {
        ent.Comp.Enabled = args.Enabled;
        if (!args.Enabled)
            SetRunning(ent, false);
        Changed(ent);
    }

    private void SetTemperature(Entity<PlumbingReactorComponent> ent, ref PlumbingReactorSetTemperatureMessage args)
    {
        if (!float.IsFinite(args.Temperature))
            return;
        ent.Comp.TargetTemperature = Math.Clamp(args.Temperature, Atmospherics.TCMB, ent.Comp.MaxTemperature);
        Changed(ent);
    }

    private bool ValidReagent(EntityUid uid, EntityUid actor, string id, string error)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
            return false;
        if (_prototypes.HasIndex<ReagentPrototype>(id))
            return true;
        _popup.PopupEntity(Loc.GetString(error, ("reagent", id)), uid, actor);
        return false;
    }

    private void SetTarget(Entity<PlumbingReactorComponent> ent, ref PlumbingReactorSetTargetMessage args)
    {
        if (args.Quantity <= 0 || !ValidReagent(ent, args.Actor, args.ReagentId, "plumbing-reactor-invalid-reagent") ||
            !_solutions.TryGetSolution(ent.Owner, ent.Comp.BufferSolutionName, out _, out var buffer))
            return;

        var targets = ent.Comp.ReagentTargets;
        if (targets.Count >= ent.Comp.MaxTargets && !targets.ContainsKey(args.ReagentId))
        {
            _popup.PopupEntity(Loc.GetString("plumbing-reactor-target-limit"), ent, args.Actor);
            return;
        }

        var room = buffer.MaxVolume;
        foreach (var (id, amount) in targets)
        {
            if (id != args.ReagentId)
                room -= amount;
        }
        if (room <= 0)
        {
            _popup.PopupEntity(Loc.GetString("plumbing-reactor-recipe-full"), ent, args.Actor);
            return;
        }

        var quantity = FixedPoint2.Min(args.Quantity, room);
        if (!CanChangeReactorTarget(ent, args.Actor, buffer, args.ReagentId, quantity))
            return;

        targets[args.ReagentId] = quantity;
        Changed(ent);
    }

    private void RemoveTarget(Entity<PlumbingReactorComponent> ent, ref PlumbingReactorRemoveTargetMessage args)
    {
        if (string.IsNullOrEmpty(args.ReagentId) || !ent.Comp.ReagentTargets.ContainsKey(args.ReagentId) ||
            !_solutions.TryGetSolution(ent.Owner, ent.Comp.BufferSolutionName, out _, out var buffer) ||
            !CanChangeReactorTarget(ent, args.Actor, buffer, args.ReagentId))
            return;

        ent.Comp.ReagentTargets.Remove(args.ReagentId);
        Changed(ent);
    }

    private void ClearTargets(Entity<PlumbingReactorComponent> ent, ref PlumbingReactorClearTargetsMessage args)
    {
        if (!_solutions.TryGetSolution(ent.Owner, ent.Comp.BufferSolutionName, out _, out var buffer) ||
            !CanChangeReactorTarget(ent, args.Actor, buffer))
            return;

        ent.Comp.ReagentTargets.Clear();
        Changed(ent);
    }

    private void ToggleFilter(Entity<PlumbingFilterComponent> ent, ref PlumbingFilterToggleMessage args)
    {
        ent.Comp.Enabled = args.Enabled;
        Changed(ent);
    }

    private void AddFilter(Entity<PlumbingFilterComponent> ent, ref PlumbingFilterAddReagentMessage args)
    {
        if (ent.Comp.FilteredReagents.Count < ent.Comp.MaxReagents &&
            ValidReagent(ent, args.Actor, args.ReagentId, "plumbing-filter-invalid-reagent") && ent.Comp.FilteredReagents.Add(args.ReagentId))
            Changed(ent);
    }

    private void RemoveFilter(Entity<PlumbingFilterComponent> ent, ref PlumbingFilterRemoveReagentMessage args)
    {
        if (ent.Comp.FilteredReagents.Remove(args.ReagentId))
            Changed(ent);
    }

    private void ClearFilter(Entity<PlumbingFilterComponent> ent, ref PlumbingFilterClearMessage args)
    {
        ent.Comp.FilteredReagents.Clear();
        Changed(ent);
    }

    private void TogglePress(Entity<PlumbingPillPressComponent> ent, ref PlumbingPillPressToggleMessage args)
    {
        ent.Comp.Enabled = args.Enabled;
        if (!args.Enabled)
            SetRunning(ent, false);
        Changed(ent);
    }

    private void RejectPressSetting(EntityUid uid, EntityUid actor, string? message = null)
    {
        _popup.PopupEntity(message ?? Loc.GetString("plumbing-pill-press-invalid-setting"), uid, actor);
        QueueUi(uid);
    }

    private void SetPressBatch(Entity<PlumbingPillPressComponent> ent, EntityUid actor, uint dosage, bool mixing, float ratio)
    {
        var press = ent.Comp;
        if (!_solutions.TryGetSolution(ent.Owner, press.BufferSolutionName, out _, out var buffer))
        {
            RejectPressSetting(ent, actor);
            return;
        }
        if (dosage == 0 || dosage > buffer.MaxVolume.Int())
        {
            RejectPressSetting(ent, actor, Loc.GetString("plumbing-pill-press-dose-range", ("max", buffer.MaxVolume.Int())));
            return;
        }

        if (mixing)
        {
            if (!TryGetPressMix(ent, press, dosage, ratio, out var east, out var west))
            {
                RejectPressSetting(ent, actor);
                return;
            }

            var actualRatio = east.Amount.Value / (float)dosage;
            if (MathF.Round(ratio, 2) != MathF.Round(actualRatio, 2))
                _popup.PopupEntity(Loc.GetString("plumbing-pill-press-rounded", ("east", east.Amount), ("west", west.Amount)), ent, actor);
        }

        press.Dosage = dosage;
        press.MixingEnabled = mixing;
        press.InletRatioEast = ratio;
        Changed(ent);
    }

    private void SetDose(Entity<PlumbingPillPressComponent> ent, ref PlumbingPillPressSetDosageMessage args)
    {
        SetPressBatch(ent, args.Actor, args.Dosage, ent.Comp.MixingEnabled, ent.Comp.InletRatioEast);
    }

    private void SetOutput(Entity<PlumbingPillPressComponent> ent, ref PlumbingPillPressSetOutputModeMessage args)
    {
        if (!Enum.IsDefined(args.OutputMode))
        {
            RejectPressSetting(ent, args.Actor);
            return;
        }
        ent.Comp.OutputMode = args.OutputMode;
        Changed(ent);
    }

    private void SetPill(Entity<PlumbingPillPressComponent> ent, ref PlumbingPillPressSetPillTypeMessage args)
    {
        if (args.PillType >= SharedChemMaster.PillTypes)
        {
            RejectPressSetting(ent, args.Actor);
            return;
        }
        ent.Comp.PillType = args.PillType;
        Changed(ent);
    }

    private void SetMixing(Entity<PlumbingPillPressComponent> ent, ref PlumbingPillPressSetMixingMessage args)
    {
        if (ent.Comp.MixingEnabled == args.MixingEnabled)
            return;
        SetPressBatch(ent, args.Actor, ent.Comp.Dosage, args.MixingEnabled, ent.Comp.InletRatioEast);
    }

    private void SetRatio(Entity<PlumbingPillPressComponent> ent, ref PlumbingPillPressSetInletRatioMessage args)
    {
        if (!Enum.IsDefined(args.Inlet) || !float.IsFinite(args.Ratio) || args.Ratio is < 0 or > 100)
        {
            RejectPressSetting(ent, args.Actor, Loc.GetString("plumbing-pill-press-ratio-range"));
            return;
        }
        var east = args.Inlet == PillPressInlet.East ? args.Ratio : 100 - args.Ratio;
        SetPressBatch(ent, args.Actor, ent.Comp.Dosage, ent.Comp.MixingEnabled, east);
    }

    private void ToggleSynthesizer(Entity<PlumbingSynthesizerComponent> ent, ref PlumbingSynthesizerToggleMessage args)
    {
        ent.Comp.Enabled = args.Enabled;
        if (!args.Enabled)
            SetRunning(ent, false);
        Changed(ent);
    }

    private void SelectReagent(Entity<PlumbingSynthesizerComponent> ent, ref PlumbingSynthesizerSelectReagentMessage args)
    {
        if (args.ReagentId != null && !ent.Comp.GeneratableReagents.ContainsKey(args.ReagentId))
            return;
        ent.Comp.SelectedReagent = args.ReagentId;
        Changed(ent);
    }

    private Dictionary<string, FixedPoint2> Contents(EntityUid uid, string name)
    {
        var contents = new Dictionary<string, FixedPoint2>();
        if (!_solutions.TryGetSolution(uid, name, out _, out var solution))
            return contents;
        foreach (var (id, amount) in solution.Contents)
        {
            var key = id.Prototype.Id;
            contents[key] = contents.GetValueOrDefault(key) + amount;
        }
        return contents;
    }

    private FixedPoint2 Volume(EntityUid uid, string name)
    {
        return _solutions.TryGetSolution(uid, name, out _, out var solution) ? solution.Volume : FixedPoint2.Zero;
    }

    private void UpdateUi(EntityUid uid)
    {
        if (!TryComp<ActivatableUIComponent>(uid, out var activatable) || activatable.Key is not { } key || !_ui.IsUiOpen(uid, key))
            return;

        switch (key)
        {
            case PlumbingFilterUiKey when TryComp<PlumbingFilterComponent>(uid, out var filter):
                _ui.SetUiState(uid, key, new PlumbingFilterBoundUserInterfaceState(new(filter.FilteredReagents), filter.Enabled));
                break;
            case PlumbingReactorUiKey when TryComp<PlumbingReactorComponent>(uid, out var reactor):
                if (!_solutions.TryGetSolution(uid, reactor.BufferSolutionName, out _, out var buffer))
                    break;
                _ui.SetUiState(uid, key, new PlumbingReactorBoundUserInterfaceState(new(reactor.ReagentTargets),
                    Contents(uid, reactor.BufferSolutionName), Contents(uid, reactor.OutputSolutionName),
                    reactor.Enabled, reactor.TargetTemperature, buffer.Temperature));
                break;
            case PlumbingPillPressUiKey when TryComp<PlumbingPillPressComponent>(uid, out var press):
                _ui.SetUiState(uid, key, new PlumbingPillPressBoundUserInterfaceState(Volume(uid, press.BufferSolutionName), press.Dosage,
                    press.OutputMode, press.PillType, press.Enabled, press.MixingEnabled, press.InletRatioEast, 100 - press.InletRatioEast,
                    Volume(uid, press.StagingEastSolutionName), Volume(uid, press.StagingWestSolutionName)));
                break;
            case PlumbingSynthesizerUiKey when TryComp<PlumbingSynthesizerComponent>(uid, out var synth):
                var choices = new Dictionary<string, float>();
                foreach (var (id, cost) in synth.GeneratableReagents)
                    choices.Add(id, cost);
                var charge = _powerCell.TryGetBatteryFromSlot(uid, out var cell) && cell.MaxCharge > 0 ? cell.CurrentCharge / cell.MaxCharge : 0;
                _ui.SetUiState(uid, key, new PlumbingSynthesizerBoundUserInterfaceState(choices, synth.SelectedReagent?.Id,
                    Contents(uid, synth.BufferSolutionName), synth.Enabled, charge));
                break;
            case PlumbingSmartDispenserUiKey when TryComp<PlumbingSmartDispenserComponent>(uid, out var dispenser):
                _ui.SetUiState(uid, key, new PlumbingSmartDispenserState(Contents(uid, dispenser.SolutionName), dispenser.MaxPerReagent));
                break;
        }
    }
}
