using System.Text.RegularExpressions;
using Content.Server.Chemistry.EntitySystems;
using Content.Server.Hands.Systems;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Administration.Logs;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Database;
using Content.Shared.FixedPoint;
using Content.Shared.Hands;
using Content.Shared.Interaction;
using Content.Shared.Labels.Components;
using Content.Shared.Nutrition.EntitySystems;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Plumbing;

public sealed partial class PlumbingSystem
{
    [Dependency] private ISharedAdminLogManager _adminLog = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private InjectorSystem _injectors = default!;
    [Dependency] private OpenableSystem _openable = default!;

    private List<(string Name, string Id)>? _reagentNames;
    private Dictionary<string, string> _reagentLabels = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<(EntityUid Dispenser, EntityUid Actor)> _containerUpdates = new();
    private uint _nextContainerId;

    private void InitializeDispenser()
    {
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnReload);
        SubscribeLocalEvent<PlumbingBoundContainerComponent, SolutionContainerChangedEvent>(QueueContainerUpdate);
        SubscribeLocalEvent<PlumbingBoundContainerComponent, GotUnequippedHandEvent>(QueueContainerUpdate);
        SubscribeLocalEvent<PlumbingBoundContainerComponent, ComponentShutdown>(QueueContainerUpdate);
        SubscribeLocalEvent<PlumbingSmartDispenserComponent, ComponentShutdown>(OnDispenserShutdown);
        SubscribeLocalEvent<PlumbingSmartDispenserComponent, InteractUsingEvent>(OnUseDispenser);
        Subs.BuiEvents<PlumbingSmartDispenserComponent>(PlumbingSmartDispenserUiKey.Key, subs =>
        {
            subs.Event<BoundUIClosedEvent>(OnDispenserClosed);
            subs.Event<PlumbingRequestContainerMessage>(OnRequestContainer);
            subs.Event<PlumbingDispenseMessage>(OnDispense);
            subs.Event<PlumbingClearMessage>(OnClearContainer);
        });
    }

    private void OnReload(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<ReagentPrototype>())
            _reagentNames = null;
    }

    private void QueueContainerUpdate<T>(Entity<PlumbingBoundContainerComponent> ent, ref T args)
    {
        foreach (var viewer in ent.Comp.Viewers)
            _containerUpdates.Add(viewer);
    }

    private void UpdateDispenserContainers()
    {
        foreach (var (uid, actor) in _containerUpdates)
        {
            if (TryComp<PlumbingSmartDispenserComponent>(uid, out var dispenser) && dispenser.HeldContainers.ContainsKey(actor))
                SendContainer((uid, dispenser), actor);
        }
        _containerUpdates.Clear();
    }

    private void RemoveViewer(EntityUid item, EntityUid dispenser, EntityUid actor)
    {
        if (TryComp<PlumbingBoundContainerComponent>(item, out var bound) &&
            bound.Viewers.Remove((dispenser, actor)) && bound.Viewers.Count == 0 && !TerminatingOrDeleted(item))
            RemCompDeferred<PlumbingBoundContainerComponent>(item);
    }

    private void UnbindContainer(Entity<PlumbingSmartDispenserComponent> ent, EntityUid actor)
    {
        if (ent.Comp.HeldContainers.Remove(actor, out var binding))
            RemoveViewer(binding.Item, ent.Owner, actor);
    }

    private void OnDispenserShutdown(Entity<PlumbingSmartDispenserComponent> ent, ref ComponentShutdown args)
    {
        foreach (var (actor, binding) in ent.Comp.HeldContainers)
            RemoveViewer(binding.Item, ent.Owner, actor);
        ent.Comp.HeldContainers.Clear();
    }

    private void OnDispenserClosed(Entity<PlumbingSmartDispenserComponent> ent, ref BoundUIClosedEvent args)
    {
        UnbindContainer(ent, args.Actor);
    }

    private void OnUseDispenser(Entity<PlumbingSmartDispenserComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !Transform(ent).Anchored || !_power.IsPowered(ent) ||
            !_hands.IsHolding(args.User, args.Used, out _) || !TryGetOutput(args.Used, out var target))
            return;

        args.Handled = true;
        if (TryComp<LabelComponent>(args.Used, out var label) && !string.IsNullOrWhiteSpace(label.CurrentLabel) &&
            MatchLabel(label.CurrentLabel) is { } reagent)
        {
            Dispense(ent, args.User, args.Used, target, reagent, target.Comp.Solution.AvailableVolume);
            return;
        }

        var key = PlumbingSmartDispenserUiKey.Key;
        var open = _ui.IsUiOpen(ent.Owner, key, args.User);
        if (!open)
        {
            _ui.OpenUi(ent.Owner, key, args.User);
            if (!_ui.IsUiOpen(ent.Owner, key, args.User))
                return;
        }

        if (!ent.Comp.HeldContainers.TryGetValue(args.User, out var binding) ||
            binding.Item != args.Used || binding.Solution != target.Owner)
        {
            UnbindContainer(ent, args.User);
            ent.Comp.HeldContainers[args.User] = new(args.Used, target.Owner, ++_nextContainerId);
            EnsureComp<PlumbingBoundContainerComponent>(args.Used).Viewers.Add((ent.Owner, args.User));
        }
        if (open)
            SendContainer(ent, args.User, true);
    }

    private bool TryGetOutput(EntityUid item, out Entity<SolutionComponent> output)
    {
        output = default;
        if (TerminatingOrDeleted(item) || EntityManager.IsQueuedForDeletion(item) ||
            TryComp<InjectorComponent>(item, out var syringe) && syringe.InjectOnly ||
            TryComp<SolutionTransferComponent>(item, out var transfer) && !transfer.CanReceive)
            return false;

        if (_solutions.TryGetFitsInDispenser(item, out var soln, out _) ||
            !_openable.IsClosed(item) && _solutions.TryGetRefillableSolution(item, out soln, out _) ||
            syringe != null && _solutions.TryGetSolution(item, syringe.SolutionName, out soln, out _))
        {
            output = soln.Value;
            return true;
        }
        return false;
    }

    private bool TryGetHeld(Entity<PlumbingSmartDispenserComponent> ent, EntityUid actor, out PlumbingContainerBinding binding,
        out Entity<SolutionComponent> target)
    {
        target = default;
        return ent.Comp.HeldContainers.TryGetValue(actor, out binding!) && _hands.IsHolding(actor, binding.Item, out _) &&
            Transform(ent).Anchored && _power.IsPowered(ent) && TryGetOutput(binding.Item, out target) &&
            target.Owner == binding.Solution && !EntityManager.IsQueuedForDeletion(target.Owner);
    }

    private void OnRequestContainer(Entity<PlumbingSmartDispenserComponent> ent, ref PlumbingRequestContainerMessage args)
    {
        if (ent.Comp.HeldContainers.ContainsKey(args.Actor))
            SendContainer(ent, args.Actor, true);
    }

    private static bool SameContents(ContainerInfo? snapshot, Solution solution)
    {
        if (snapshot?.Reagents is not { } entries || snapshot.CurrentVolume != solution.Volume ||
            snapshot.MaxVolume != solution.MaxVolume || entries.Count != solution.Contents.Count)
            return false;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = solution.Contents[i];
            if (entries[i].Quantity != entry.Quantity || entries[i].Reagent != entry.Reagent)
                return false;
        }
        return true;
    }

    private void SendContainer(Entity<PlumbingSmartDispenserComponent> ent, EntityUid actor, bool force = false)
    {
        if (!TryGetHeld(ent, actor, out var binding, out var target))
        {
            UnbindContainer(ent, actor);
            _ui.ServerSendUiMessage(ent.Owner, PlumbingSmartDispenserUiKey.Key, new PlumbingContainerMessage(null, 0, 0), actor);
            return;
        }

        var solution = target.Comp.Solution;
        var name = Name(binding.Item);
        if (binding.Snapshot?.DisplayName != name || !SameContents(binding.Snapshot, solution))
        {
            binding.Snapshot = new ContainerInfo(name, solution.Volume, solution.MaxVolume) { Reagents = new(solution.Contents) };
            binding.Revision = ++_nextContainerId;
        }
        else if (!force)
            return;

        _ui.ServerSendUiMessage(ent.Owner, PlumbingSmartDispenserUiKey.Key,
            new PlumbingContainerMessage(binding.Snapshot, binding.Id, binding.Revision), actor);
    }

    private void RejectContainerAction(Entity<PlumbingSmartDispenserComponent> ent, EntityUid actor, bool changed)
    {
        var message = changed ? "plumbing-smart-dispenser-container-changed" : "plumbing-smart-dispenser-no-container";
        _popup.PopupEntity(Loc.GetString(message), ent, actor);
        SendContainer(ent, actor, true);
    }

    private void OnClearContainer(Entity<PlumbingSmartDispenserComponent> ent, ref PlumbingClearMessage args)
    {
        var held = TryGetHeld(ent, args.Actor, out var binding, out var target);
        if (!held || binding.Revision != args.Revision || !SameContents(binding.Snapshot, target.Comp.Solution))
        {
            RejectContainerAction(ent, args.Actor, held);
            return;
        }

        var item = binding.Item;
        if (target.Comp.Solution.Volume <= 0 || TryComp<RefillableSolutionComponent>(item, out var refill) && refill.PreventTransferOut)
            return;

        var contents = SharedSolutionContainerSystem.ToPrettyString(target.Comp.Solution);
        _solutions.RemoveAllSolution(target);
        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(args.Actor):user} cleared {contents} from {ToPrettyString(item):target} using {ToPrettyString(ent):dispenser}");
    }

    private void OnDispense(Entity<PlumbingSmartDispenserComponent> ent, ref PlumbingDispenseMessage args)
    {
        if (!Enum.IsDefined(args.Amount) || string.IsNullOrEmpty(args.Reagent) || args.Reagent.Length > 128)
            return;

        var held = TryGetHeld(ent, args.Actor, out var binding, out var target);
        if (!held || binding.Id != args.BindingId)
        {
            RejectContainerAction(ent, args.Actor, held);
            return;
        }
        Dispense(ent, args.Actor, binding.Item, target, args.Reagent, (int)args.Amount);
    }

    private void Dispense(Entity<PlumbingSmartDispenserComponent> ent, EntityUid actor, EntityUid item,
        Entity<SolutionComponent> target, string reagent, FixedPoint2 requested)
    {
        if (!_prototypes.TryIndex<ReagentPrototype>(reagent, out var proto) ||
            !_solutions.TryGetSolution(ent.Owner, ent.Comp.SolutionName, out var source, out var stock))
            return;

        if (TryComp<InjectorComponent>(item, out var syringe) && syringe.ReagentWhitelist is { } whitelist && !whitelist.Contains(reagent))
        {
            _popup.PopupEntity(Loc.GetString("plumbing-smart-dispenser-incompatible"), ent, actor);
            return;
        }

        var attempt = new SolutionTransferAttemptEvent(ent.Owner, item);
        RaiseLocalEvent(item, ref attempt);
        if (attempt.CancelReason is { } reason)
        {
            _popup.PopupEntity(reason, ent, actor);
            return;
        }

        var destination = target.Comp.Solution;
        var limit = FixedPoint2.Min(requested, destination.AvailableVolume);
        if (TryComp<RefillableSolutionComponent>(item, out var refill) && refill.MaxRefill is { } max)
            limit = FixedPoint2.Min(limit, max);
        if (limit <= 0)
        {
            _popup.PopupEntity(Loc.GetString("plumbing-smart-dispenser-jug-full"), ent, actor);
            return;
        }

        var moved = FixedPoint2.Zero;
        for (var i = stock.Contents.Count - 1; i >= 0 && moved < limit; i--)
        {
            var entry = stock.Contents[i];
            if (entry.Reagent.Prototype == reagent)
                moved += MoveExact(stock, destination, entry.Reagent, limit - moved);
        }

        if (moved <= 0)
        {
            _popup.PopupEntity(Loc.GetString("plumbing-smart-dispenser-not-in-stock", ("reagent", proto.LocalizedName)), ent, actor);
            return;
        }

        _adminLog.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(actor):user} dispensed {moved}u of {proto.ID:reagent} from {ToPrettyString(ent):dispenser} into {ToPrettyString(item):target}");
        _solutions.UpdateChemicals(source.Value);
        _solutions.UpdateChemicals(target);
        if (!TerminatingOrDeleted(item))
        {
            if (syringe is { ToggleState: InjectorToggleMode.Draw } && destination.AvailableVolume == 0)
                _injectors.SetMode((item, syringe), InjectorToggleMode.Inject);
            var transferred = new SolutionTransferredEvent(ent.Owner, item, actor, moved);
            RaiseLocalEvent(item, ref transferred);
        }
        _popup.PopupEntity(Loc.GetString("plumbing-smart-dispenser-filled", ("amount", moved), ("reagent", proto.LocalizedName)), ent, actor);
    }

    [GeneratedRegex(@"\\?\[[^\]]*\]")]
    private static partial Regex LabelMarkup();

    [GeneratedRegex(@"\s+\(\d{1,3}(?:[.,]\d+)?%\)$")]
    private static partial Regex LabelPurity();

    [GeneratedRegex(@"^[^\p{L}\p{N}]*(\p{L}[\p{L} ]*)(?=$|[|/+,;:])")]
    private static partial Regex LabelToken();

    private string? MatchLabel(string label)
    {
        if (_reagentNames == null)
        {
            _reagentNames = new();
            _reagentLabels.Clear();
            foreach (var proto in _prototypes.EnumeratePrototypes<ReagentPrototype>())
            {
                var name = proto.LocalizedName;
                _reagentNames.Add((name, proto.ID));
                _reagentLabels[proto.ID] = proto.ID;
                _reagentLabels.TryAdd(name, proto.ID);
            }
            _reagentNames.Sort((a, b) => a.Name.Length.CompareTo(b.Name.Length));
        }

        var stripped = LabelMarkup().Replace(label, "").Trim();
        if (_reagentLabels.TryGetValue(stripped, out var exact))
            return exact;

        var purity = LabelPurity().Match(stripped);
        if (purity.Success)
            return _reagentLabels.GetValueOrDefault(stripped[..purity.Index]);

        var token = LabelToken().Match(stripped).Groups[1].Value.TrimEnd();
        if (token.Length < 2)
            return null;

        foreach (var (name, id) in _reagentNames)
        {
            if (name.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                return id;
        }

        string? best = null;
        var bestScore = int.MaxValue;
        var compact = token.Replace(" ", "");
        foreach (var (name, id) in _reagentNames)
        {
            var start = -1;
            var prefix = 0;
            var cursor = 0;
            for (var i = 0; i < name.Length; i++)
            {
                if (char.ToLowerInvariant(name[i]) != char.ToLowerInvariant(compact[cursor]))
                    continue;
                if (start < 0)
                    start = i;
                if (i == prefix)
                    prefix++;
                if (++cursor != compact.Length)
                    continue;
                var score = -prefix * 100000 + (i - start) * 1000 + name.Length;
                if (score < bestScore)
                {
                    best = id;
                    bestScore = score;
                }
                break;
            }
        }
        return best;
    }
}
