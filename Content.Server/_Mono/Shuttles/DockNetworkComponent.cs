using Content.Shared.NodeContainer.NodeGroups;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Shuttles;

[RegisterComponent]
public sealed partial class DockNetworkComponent : Component
{
    /// <summary>
    /// Power cable networks allowed through this airlock. Both ends must allow the same network.
    /// </summary>
    [DataField(required: true)]
    public HashSet<NodeGroupID> Networks = new();

    internal DockNetworkComponent? Peer;
    internal Entity<MapGridComponent> Grid;
    internal Vector2i Tile;
    internal Direction Facing;
}
