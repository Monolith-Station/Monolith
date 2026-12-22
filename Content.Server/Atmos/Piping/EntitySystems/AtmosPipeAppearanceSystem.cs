using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Server.NodeContainer;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.NodeContainer;
using Robust.Shared.Map.Components;

namespace Content.Server.Atmos.Piping.EntitySystems;

public sealed partial class AtmosPipeAppearanceSystem : SharedAtmosPipeAppearanceSystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PipeAppearanceComponent, NodeGroupsRebuilt>(OnNodeUpdate);
    }

    private void OnNodeUpdate(EntityUid uid, PipeAppearanceComponent component, ref NodeGroupsRebuilt args)
    {
        UpdateAppearance(args.NodeOwner);
    }

    private void UpdateAppearance(EntityUid uid, AppearanceComponent? appearance = null, NodeContainerComponent? container = null,
        TransformComponent? xform = null)
    {
        if (!Resolve(uid, ref appearance, ref container, ref xform, false))
            return;

        if (!TryComp<MapGridComponent>(xform.GridUid, out var grid))
            return;

        // Mono Start
        var numberOfPipeLayers = GetNumberOfPipeLayers(uid, out _);
        var tile = _map.TileIndicesFor(xform.GridUid.Value, grid, xform.Coordinates);
        var netConnectedDirections = 0;

        // get connected entities
        foreach (var node in container.Nodes.Values)
        {
            if (node is not PipeNode pipe || (int)pipe.CurrentPipeLayer >= numberOfPipeLayers)
                continue;

            var directions = PipeDirection.None;
            foreach (var neighbour in node.ReachableNodes)
            {
                if (neighbour is not PipeNode || neighbour.Owner == uid)
                    continue;

                var other = Transform(neighbour.Owner);
                if (other.GridUid != xform.GridUid && (pipe is not DockablePipeNode || neighbour is not DockablePipeNode))
                    continue;

                var otherTile = _map.TileIndicesFor(xform.GridUid.Value, grid, other.Coordinates);
                directions |= (otherTile - tile) switch
                {
                    (0, 1) => PipeDirection.North,
                    (0, -1) => PipeDirection.South,
                    (1, 0) => PipeDirection.East,
                    (-1, 0) => PipeDirection.West,
                    _ => PipeDirection.None
                };
            }

            netConnectedDirections |= (int)directions << (PipeDirectionHelpers.PipeDirections * (int)pipe.CurrentPipeLayer);
        }
        // Mono End

        _appearance.SetData(uid, PipeVisuals.VisualState, netConnectedDirections, appearance);
    }
}
