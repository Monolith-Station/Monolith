using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.NodeContainer;

namespace Content.Server._Mono.Plumbing;

[ByRefEvent]
public record struct PlumbingBeakerChangedEvent;

public sealed partial class PlumbingSystem
{
    private const int MaxOutletsPerPull = 16;
    private const int MaxReagentsPerOutlet = 16;
    private EntityQuery<PlumbingOutletComponent> _outlets;

    private Solution _transferPortion = new(1);

    public FixedPoint2 MoveExact(Solution source, Solution destination, ReagentId id, FixedPoint2 requested, bool preserveOrder = false)
    {
        if (source == destination || requested <= 0 || destination.AvailableVolume <= 0)
            return FixedPoint2.Zero;

        var amount = FixedPoint2.Min(requested, destination.AvailableVolume);
        var removed = source.RemoveReagent(id, amount, preserveOrder);
        if (removed <= 0)
            return FixedPoint2.Zero;

        if (destination.Volume == 0)
            destination.Temperature = source.Temperature;

        if (destination.Temperature == source.Temperature)
            destination.AddReagent(id, removed);
        else
        {
            _transferPortion.Temperature = source.Temperature;
            _transferPortion.AddReagent(id, removed);
            destination.AddSolution(_transferPortion, _prototypes);
            _transferPortion.RemoveAllSolution();
        }
        return removed;
    }

    private void FillInlets(EntityUid uid, PlumbingInletComponent inlet, FixedPoint2 budget)
    {
        if (!_solutions.TryGetSolution(uid, inlet.SolutionName, out var destination, out var solution) ||
            solution.AvailableVolume <= 0 || !TryComp<NodeContainerComponent>(uid, out var container))
            return;

        var names = inlet.InletNames;
        var limit = FixedPoint2.Min(solution.AvailableVolume, budget);
        var remaining = limit;
        for (var i = 0; i < names.Length && remaining > 0; i++)
        {
            var name = names[(inlet.NextInlet + i) % names.Length];
            remaining -= Pull(uid, container, name, destination.Value, remaining, updateDestination: false);
        }

        if (remaining < limit && !TerminatingOrDeleted(destination.Value))
            _solutions.UpdateChemicals(destination.Value);
        if (names.Length > 1)
            inlet.NextInlet = (inlet.NextInlet + 1) % names.Length;
    }

    private FixedPoint2 Pull(EntityUid uid, NodeContainerComponent container, string inletName,
        Entity<SolutionComponent> destination, FixedPoint2 requested, PlumbingReactorComponent? reactor = null, bool updateDestination = true)
    {
        var remaining = FixedPoint2.Min(requested, destination.Comp.Solution.AvailableVolume);
        if (remaining <= 0 || !container.Nodes.TryGetValue(inletName, out var node) ||
            node is not PlumbingNode { NodeGroup: PlumbingNet { Removed: false, Remaking: false, Invalidated: false } net } inlet ||
            inlet.Deleting || inlet.FlaggedForFlood || net.Outlets.Count == 0)
            return FixedPoint2.Zero;

        TryComp<PlumbingSmartDispenserComponent>(uid, out var dispenser);
        var count = net.Outlets.Count;
        var start = inlet.NextOutlet % count;
        var checkedCount = 0;
        var initial = remaining;
        while (checkedCount < Math.Min(count, MaxOutletsPerPull) && remaining > 0 && !net.Invalidated)
        {
            var port = net.Outlets[(start + checkedCount++) % count];
            var owner = port.Owner;
            if (owner == uid || port.Deleting || port.FlaggedForFlood || port.NodeGroup != net ||
                !_outlets.TryComp(owner, out var outlet) || !outlet.Enabled || !port.Connectable(EntityManager) ||
                !TryGetSource(owner, outlet, out var source) || source.Owner == destination.Owner || source.Comp.Solution.Volume <= 0)
                continue;

            var moved = PullFromOutlet(port, source.Comp.Solution, destination.Comp.Solution, remaining, reactor, dispenser);
            if (moved <= 0)
                continue;

            remaining -= moved;
            _solutions.UpdateChemicals(source);
            if (outlet.ContainerSlotId != null)
                _beakerUpdates.Add(owner);
        }

        inlet.NextOutlet = (start + (checkedCount == count ? 1 : checkedCount)) % count;
        if (updateDestination && remaining != initial && !TerminatingOrDeleted(destination))
            _solutions.UpdateChemicals(destination);
        return initial - remaining;
    }

    private bool TryGetSource(EntityUid uid, PlumbingOutletComponent outlet, out Entity<SolutionComponent> source)
    {
        source = default;
        Entity<SolutionComponent>? soln;
        if (outlet.ContainerSlotId is { } slot)
        {
            if (_slots.GetItemOrNull(uid, slot) is not { } item || EntityManager.IsQueuedForDeletion(item) ||
                !_solutions.TryGetFitsInDispenser(item, out soln, out _) ||
                TryComp<RefillableSolutionComponent>(item, out var refill) && refill.PreventTransferOut)
                return false;
        }
        else if (!_solutions.TryGetSolution(uid, outlet.SolutionName, out soln, out _))
            return false;

        source = soln.Value;
        return !EntityManager.IsQueuedForDeletion(source.Owner);
    }

    private FixedPoint2 PullFromOutlet(PlumbingNode port, Solution source, Solution destination,
        FixedPoint2 budget, PlumbingReactorComponent? reactor, PlumbingSmartDispenserComponent? dispenser)
    {
        TryComp<PlumbingFilterComponent>(port.Owner, out var filter);
        TryComp<PlumbingSynthesizerComponent>(port.Owner, out var synth);
        var moved = FixedPoint2.Zero;
        var checks = Math.Min(MaxReagentsPerOutlet, source.Contents.Count);
        while (checks-- > 0 && moved < budget && source.Contents.Count > 0)
        {
            var index = port.NextReagent % source.Contents.Count;
            var entry = source.Contents[index];
            var prototype = entry.Reagent.Prototype.Id;
            port.NextReagent = index + 1;
            if (filter != null && (port.Name == filter.FilterNodeName) != (filter.Enabled && filter.FilteredReagents.Contains(prototype)))
                continue;
            if (synth != null && synth.SelectedReagent != entry.Reagent.Prototype)
                continue;

            var amount = FixedPoint2.Min(entry.Quantity, budget - moved);
            if (reactor != null)
            {
                if (!reactor.ReagentTargets.TryGetValue(prototype, out var target))
                    continue;
                amount = FixedPoint2.Min(amount, target - destination.GetTotalPrototypeQuantity(prototype));
            }
            if (dispenser != null)
                amount = FixedPoint2.Min(amount, dispenser.MaxPerReagent - destination.GetTotalPrototypeQuantity(prototype));

            var transferred = MoveExact(source, destination, entry.Reagent, amount);
            if (transferred == entry.Quantity)
                port.NextReagent = index;
            moved += transferred;
        }
        return moved;
    }
}
