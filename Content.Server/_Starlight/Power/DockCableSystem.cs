using Content.Server._Mono.Shuttles;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Content.Server.Power.Nodes;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Shared.NodeContainer;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map.Components;
using System.Diagnostics.CodeAnalysis;

namespace Content.Server.Power.EntitySystems;

// Mono
public sealed partial class DockCableSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private NodeGroupSystem _groups = default!;

    private Dictionary<(EntityUid Grid, Vector2i Tile), DockNetworkComponent> _ports = new();
    private EntityQuery<NodeContainerComponent> _nodes;

    internal IEnumerable<DockNetworkComponent> Ports => _ports.Values;

    public override void Initialize()
    {
        base.Initialize();
        _nodes = GetEntityQuery<NodeContainerComponent>();
        SubscribeLocalEvent<DockNetworkComponent, DockEvent>(OnDock);
        SubscribeLocalEvent<DockNetworkComponent, UndockEvent>(OnUndock);
        SubscribeLocalEvent<DockNetworkComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DockNetworkComponent, MoveEvent>(OnMove);
    }

    private void OnDock(Entity<DockNetworkComponent> ent, ref DockEvent args)
    {
        if (ent.Comp.Peer != null ||
            (args.DockA.DockType & args.DockB.DockType & DockType.Airlock) == 0 ||
            !TryComp<DockingComponent>(ent, out var dock) ||
            dock.DockedWith is not { } other ||
            !TryComp<DockNetworkComponent>(other, out var peer) ||
            !TryLocate(ent.Comp, Transform(ent)) || !TryLocate(peer, Transform(other)))
            return;

        Connect(ent.Comp, peer);
        Connect(peer, ent.Comp);
    }

    private bool TryLocate(DockNetworkComponent port, TransformComponent xform)
    {
        if (!xform.Anchored || !TryComp<MapGridComponent>(xform.GridUid, out var grid))
            return false;

        port.Grid = (xform.GridUid.Value, grid);
        port.Tile = _map.TileIndicesFor(port.Grid, xform.Coordinates);
        port.Facing = xform.LocalRotation.GetCardinalDir();
        return true;
    }

    private void OnMove(Entity<DockNetworkComponent> ent, ref MoveEvent args)
    {
        if (ent.Comp.Peer is not { } peer)
            return;

        Disconnect(ent.Comp);
        if (TryLocate(ent.Comp, args.Component))
            Connect(ent.Comp, peer);
        else
            Disconnect(peer);
    }

    private void OnUndock(Entity<DockNetworkComponent> ent, ref UndockEvent args) => DisconnectPair(ent.Comp);
    private void OnShutdown(Entity<DockNetworkComponent> ent, ref ComponentShutdown args) => DisconnectPair(ent.Comp);

    private void Connect(DockNetworkComponent port, DockNetworkComponent peer)
    {
        port.Peer = peer;
        _ports[(port.Grid.Owner, port.Tile)] = port;
        Reflood(port, peer);
    }

    private void DisconnectPair(DockNetworkComponent port)
    {
        if (port.Peer is not { } peer)
            return;

        Disconnect(port);
        Disconnect(peer);
    }

    private void Disconnect(DockNetworkComponent port)
    {
        _ports.Remove((port.Grid.Owner, port.Tile));
        Reflood(port, port.Peer!);
        port.Peer = null;
        port.Grid = default;
    }

    internal IEnumerable<Node> GetNodes(DockNetworkComponent port) => NodeHelpers.GetNodesInTile(_nodes, port.Grid, port.Tile, _map);

    private void Reflood(DockNetworkComponent port, DockNetworkComponent peer)
    {
        foreach (var node in GetNodes(port))
        {
            if (node is CableNode { Deleting: false } &&
                port.Networks.Contains(node.NodeGroupID) && peer.Networks.Contains(node.NodeGroupID))
                _groups.QueueReflood(node);
        }
    }

    public bool TryGetPort(EntityUid grid, Vector2i tile, [NotNullWhen(true)] out DockNetworkComponent? port)
    {
        return _ports.TryGetValue((grid, tile), out port);
    }

    public IEnumerable<CableNode> GetConnections(DockNetworkComponent port, CableNode source)
    {
        if (port.Peer is not { } peer ||
            !port.Networks.Contains(source.NodeGroupID) || !peer.Networks.Contains(source.NodeGroupID) ||
            !HasComp<CableComponent>(source.Owner) || Blocked(port) || Blocked(peer))
            yield break;

        foreach (var node in GetNodes(peer))
        {
            if (node is CableNode { Deleting: false } cable && cable != source &&
                cable.NodeGroupID == source.NodeGroupID && HasComp<CableComponent>(cable.Owner))
                yield return cable;
        }
    }

    private bool Blocked(DockNetworkComponent port)
    {
        foreach (var node in GetNodes(port))
        {
            if (node is CableTerminalNode && !node.Deleting &&
                Transform(node.Owner).LocalRotation.GetCardinalDir() == port.Facing)
                return true;
        }

        return false;
    }
}
