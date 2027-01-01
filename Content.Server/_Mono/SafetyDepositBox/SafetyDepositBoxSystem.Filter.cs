using Content.Server._Mono.SafetyDepositBox;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Contraband;
using Content.Shared.Item;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Whitelist;
using Robust.Shared.Containers;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    private void OnInsertAttempt(EntityUid uid, SafetyDepositBoxComponent component, ContainerIsInsertingAttemptEvent args)
    {
        if (args.Cancelled || args.Container.ID != StorageComponent.ContainerId)
            return;

        if (!TryComp<SafetyDepositFilterComponent>(uid, out var filter) || !CanDepositItem(filter, args.EntityUid))
            args.Cancel();
    }

    private void OnStackMerge(EntityUid uid, SafetyDepositFilterComponent filter, ref SharedStackSystem.StackMergeAttempt args)
    {
        if (args.Cancelled)
            return;

        var remaining = filter.MaxEntities;
        if (!CanDepositItem(filter, args.Source) ||
            !CheckDepositTree(filter, args.Target, filter.MaxDepth, ref remaining, out _, args.NewCount))
            args.Cancelled = true;
    }

    private bool CanDepositItem(SafetyDepositFilterComponent filter, EntityUid item)
    {
        var remaining = filter.MaxEntities;
        return CheckDepositTree(filter, item, filter.MaxDepth, ref remaining, out _);
    }

    private bool CheckDepositTree(SafetyDepositFilterComponent filter, EntityUid uid, int depth, ref int remaining, out long payout,
        int? stackCount = null)
    {
        payout = 0;
        if (depth < 0 || --remaining < 0 || !IsLive(uid) || !TryComp(uid, out TransformComponent? transform) ||
            _whitelist.IsBlacklistPass(filter.Restricted, uid))
            return false;

        if (TryComp<SolutionComponent>(uid, out var solution) && !CanDepositSolution(filter, solution.Solution))
            return false;

        if (TryComp<SolutionContainerManagerComponent>(uid, out var manager))
        {
            foreach (var (_, pending) in _solutions.EnumerateSolutions(manager))
            {
                if (!CanDepositSolution(filter, pending))
                    return false;
            }
        }

        if (TryComp<ContrabandComponent>(uid, out var contraband))
        {
            var fmc = contraband.TurnInValues.GetValueOrDefault("FederationMilitaryCredit");
            var dc = contraband.TurnInValues.GetValueOrDefault("Doubloon");
            payout = Math.Max(0, Math.Max(fmc, dc));
            if (TryComp<StackComponent>(uid, out var stack))
                payout *= stackCount ?? stack.Count;
        }

        var children = transform.ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (!CheckDepositTree(filter, child, depth - 1, ref remaining, out var childPayout))
                return false;
            payout += childPayout;
        }

        if (payout == 0)
            return true;

        return TryComp<ItemComponent>(uid, out var item) &&
               payout <= filter.MaxPayoutPerTile * _items.GetItemShape(item).GetArea();
    }

    private bool CanDepositSolution(SafetyDepositFilterComponent filter, Solution solution)
    {
        foreach (var entry in solution.Contents)
        {
            var id = entry.Reagent.Prototype;
            if (filter.Reagents.Contains(id) || !_prototypeManager.TryIndex(id, out var reagent))
                return false;

            if (filter.ReagentEffects.Count > 0 && HasRestrictedEffect(reagent, filter.ReagentEffects))
                return false;
        }

        return true;
    }

    private static bool HasRestrictedEffect(ReagentPrototype reagent, HashSet<string> restricted)
    {
        if (reagent.Metabolisms != null)
        {
            foreach (var metabolism in reagent.Metabolisms.Values)
            foreach (var effect in metabolism.Effects)
            {
                if (restricted.Contains(effect.GetType().Name))
                    return true;
            }
        }

        if (reagent.ReactiveEffects != null)
        {
            foreach (var reaction in reagent.ReactiveEffects.Values)
            foreach (var effect in reaction.Effects)
            {
                if (restricted.Contains(effect.GetType().Name))
                    return true;
            }
        }

        foreach (var effect in reagent.PlantMetabolisms)
        {
            if (restricted.Contains(effect.GetType().Name))
                return true;
        }

        foreach (var reaction in reagent.TileReactions)
        {
            if (restricted.Contains(reaction.GetType().Name))
                return true;
        }

        return false;
    }
}
