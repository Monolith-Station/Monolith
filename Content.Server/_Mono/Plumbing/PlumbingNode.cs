using Content.Server.NodeContainer.NodeGroups;
using Content.Server.NodeContainer.Nodes;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.NodeContainer;
using Content.Shared.NodeContainer.NodeGroups;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Plumbing;

[NodeGroup(NodeGroupID.Plumbing)]
public sealed class PlumbingNet : BaseNodeGroup
{
    public List<PlumbingNode> Outlets = new();
    public bool Invalidated;

    public override void LoadNodes(List<Node> groupNodes)
    {
        base.LoadNodes(groupNodes);
        foreach (var node in groupNodes)
        {
            if (node is PlumbingNode { Port: PlumbingPort.Outlet } outlet)
                Outlets.Add(outlet);
        }
    }
}

public enum PlumbingPort : byte
{
    Duct,
    Inlet,
    Mixing,
    Outlet,
}

public sealed partial class PlumbingNode : Node, IRotatableNode
{
    [DataField]
    public PlumbingPort Port;

    /// <summary>Restricts this node to one branch when a port type has independent networks.</summary>
    [DataField]
    public PipeDirection Mask = PipeDirection.Fourway;

    private PipeDirection _directions;

    public PipeDirection Rotated { get; private set; }
    public int NextOutlet;
    public int NextReagent;

    public override void Initialize(EntityUid owner, IEntityManager entMan)
    {
        base.Initialize(owner, entMan);
        var connector = entMan.GetComponent<PlumbingConnectorComponent>(owner);
        _directions = Mask & (Port switch
        {
            PlumbingPort.Inlet => connector.Inlets,
            PlumbingPort.Outlet => connector.Outlets,
            PlumbingPort.Mixing => connector.Mixing,
            _ => connector.Duct,
        });
        Rotated = _directions.RotatePipeDirection(entMan.GetComponent<TransformComponent>(owner).LocalRotation);
    }

    public void Invalidate()
    {
        if (NodeGroup is PlumbingNet net)
            net.Invalidated = true;
    }

    public override void OnAnchorStateChanged(IEntityManager entityManager, bool anchored)
    {
        Invalidate();
        if (anchored)
            Rotated = _directions.RotatePipeDirection(entityManager.GetComponent<TransformComponent>(Owner).LocalRotation);
    }

    public bool RotateNode(in MoveEvent ev)
    {
        var next = _directions.RotatePipeDirection(ev.NewRotation);
        if (next == Rotated)
            return false;

        Invalidate();
        Rotated = next;
        return true;
    }

    public override IEnumerable<Node> GetReachableNodes(Entity<TransformComponent> xform,
        EntityQuery<NodeContainerComponent> nodeQuery, EntityQuery<TransformComponent> xformQuery,
        Entity<MapGridComponent>? grid, IEntityManager entMan)
    {
        if (!xform.Comp.Anchored || grid is not { } gridEnt)
            yield break;

        var map = entMan.System<SharedMapSystem>();
        var tile = map.TileIndicesFor(gridEnt, xform.Comp.Coordinates);
        for (var i = 0; i < PipeDirectionHelpers.PipeDirections; i++)
        {
            var dir = (PipeDirection)(1 << i);
            if (!Rotated.HasDirection(dir))
                continue;

            foreach (var uid in map.GetAnchoredEntities(gridEnt, tile.Offset(dir.ToDirection())))
            {
                if (!nodeQuery.TryComp(uid, out var container))
                    continue;

                foreach (var node in container.Nodes.Values)
                {
                    if (node is PlumbingNode other && other.Rotated.HasDirection(dir.GetOpposite()))
                        yield return other;
                }
            }
        }
    }
}
