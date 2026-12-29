using Content.Server.Construction;
using Content.Server.Construction.Components;

namespace Content.Server._Mono.Drill;

public sealed partial class ShipDrillSystem
{
    [Dependency] private ConstructionSystem _construction = default!;

    public void DrillDeconstructible(EntityUid uid)
    {
        if (EntityManager.IsQueuedForDeletion(uid) || !TryComp<ConstructionComponent>(uid, out var construction) ||
            construction.DeconstructionNode is not { } target || construction.EdgeIndex != null ||
            construction.Node is not { } start || start == target ||
            _construction.GetCurrentGraph(uid, construction) is not { } graph || !graph.Nodes.ContainsKey(target) ||
            !graph.Nodes.TryGetValue(start, out var node) || !graph.TryPath(start, target, out var path) ||
            path.Length == 0 || !node.TryGetEdge(path[0].Name, out var edge))
            return;

        foreach (var step in edge.Steps)
        {
            _construction.PerformActions(uid, null, step.Completed);
            if (construction.Deleted || EntityManager.IsQueuedForDeletion(uid))
                return;
        }

        _construction.PerformActions(uid, null, edge.Completed);
        if (!construction.Deleted && !EntityManager.IsQueuedForDeletion(uid))
            _construction.ChangeNode(uid, null, edge.Target, construction: construction);
    }
}
