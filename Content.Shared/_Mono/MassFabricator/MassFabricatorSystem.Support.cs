using System.Linq;
using Robust.Shared.Map.Components;

namespace Content.Shared._Mono.MassFabricator;

public abstract partial class MassFabricatorSystem
{
    protected void SetStrength(Entity<MassFabricatorHologramComponent> plan, int strength)
    {
        if (plan.Comp.SupportStrength == strength)
            return;

        plan.Comp.SupportStrength = strength;
        Dirty(plan);
    }

    private void PredictSupport(MassFabricatorComponent fab)
    {
        var plans = new List<Entity<MassFabricatorHologramComponent>>();
        foreach (var uid in fab.Plans)
        {
            if (TryComp<MassFabricatorHologramComponent>(uid, out var plan) &&
                plan.BuildGrid != null && plan.PrintState != MassFabricatorPrintState.Fading)
                plans.Add((uid, plan));
        }

        foreach (var group in plans.GroupBy(p => p.Comp.BuildGrid!.Value))
            if (TryComp<MapGridComponent>(group.Key, out var grid))
                ResolveSupport((group.Key, grid), group.ToList());
    }

    protected void ResolveSupport(Entity<MapGridComponent> grid, List<Entity<MassFabricatorHologramComponent>> onGrid)
    {
        var strengths = new Dictionary<Vector2i, int>(onGrid.Count);
        foreach (var plan in onGrid)
            strengths[plan.Comp.Cell] = plan.Comp.SupportStrength;
        var queue = new Queue<Vector2i>(strengths.Where(p => p.Value > 1).Select(p => p.Key));
        while (queue.TryDequeue(out var cell))
        {
            var strength = strengths[cell] - 1;
            foreach (var offset in BuildNeighbors)
            {
                var next = cell + offset;
                if (!strengths.TryGetValue(next, out var current) || current >= strength || strength <= 0)
                    continue;

                strengths[next] = strength;
                queue.Enqueue(next);
            }
        }

        foreach (var plan in onGrid)
        {
            if (plan.Comp.SupportStrength >= 0)
                UpdateStructuralSupport(plan, plan.Comp.SupportStrength > 0, strengths[plan.Comp.Cell] > 0);
        }

        foreach (var group in onGrid.GroupBy(plan => (plan.Comp.Fabricator, plan.Comp.Blueprint, plan.Comp.Target)))
        {
            var roots = group.Where(plan => !plan.Comp.Unsupported && !plan.Comp.PrintBlocked &&
                HasPrintFooting(grid, plan.Comp.Cell)).Select(plan => plan.Comp.Cell).ToHashSet();
            var reachable = Reachable(group.Where(plan => !plan.Comp.Unsupported).Select(plan => plan.Comp.Cell),
                roots.Contains);
            foreach (var plan in group)
            {
                var blocked = !plan.Comp.Unsupported && !reachable.Contains(plan.Comp.Cell);
                if (plan.Comp.NoWaveStart == blocked)
                    continue;

                plan.Comp.NoWaveStart = blocked;
                Dirty(plan);
            }
        }
    }

    protected static HashSet<Vector2i> Reachable(IEnumerable<Vector2i> cells, Func<Vector2i, bool> isRoot)
    {
        var pending = cells.ToHashSet();
        var reached = pending.Where(isRoot).ToHashSet();
        pending.ExceptWith(reached);
        var queue = new Queue<Vector2i>(reached);
        while (queue.TryDequeue(out var cell))
        {
            foreach (var offset in BuildNeighbors)
            {
                var next = cell + offset;
                if (pending.Remove(next))
                {
                    reached.Add(next);
                    queue.Enqueue(next);
                }
            }
        }

        return reached;
    }
}
