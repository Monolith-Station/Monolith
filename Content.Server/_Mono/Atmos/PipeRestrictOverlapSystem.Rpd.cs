using Content.Server.Atmos.Components;
using Content.Server.NodeContainer.Nodes;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.NodeContainer;
using Content.Shared.RCD.Systems;
using Content.Shared.Tag;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.Atmos.EntitySystems;

public sealed partial class PipeRestrictOverlapSystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private AnchorableSystem _anchorable = default!;
    [Dependency] private TagSystem _tags = default!;

    private void OnPlanCheck(ref RpdPlanCheck args)
    {
        foreach (var node in NodeHelpers.GetNodesInTile(_nodeContainerQuery, args.Grid, args.Tile, _map))
        {
            if (node is not PipeNode { Deleting: false } pipe || pipe.CurrentPipeLayer != args.Layer ||
                (args.Ports & pipe.CurrentPipeDirection) == 0)
                continue;
            args.State = pipe.CurrentPipeDirection == args.Ports ? PlanTileState.Complete : PlanTileState.Blocked;
            return;
        }
    }

    private void OnRpdPlacement(ref RpdPlacementAttempt args)
    {
        args.Blocked |= !CanPlacePipe(args.Prototype, args.Coordinates, args.Rotation);
    }

    internal bool CanPlacePipe(EntProtoId? id, EntityCoordinates coordinates, Angle rotation)
    {
        var factory = EntityManager.ComponentFactory;
        if (!_prototypes.TryIndex(id, out var prototype) || !prototype.HasComp<PipeRestrictOverlapComponent>(factory) ||
            !prototype.TryComp<AtmosPipeLayersComponent>(out var layers, factory))
            return true;

        var gridUid = coordinates.EntityId;
        if (!TryComp<MapGridComponent>(gridUid, out var grid))
        {
            if (!_map.TryFindGridAt(_xform.ToMapCoordinates(coordinates), out gridUid, out grid))
                return true;

            coordinates = _xform.WithEntityId(coordinates, gridUid);
        }

        if (prototype.TryComp<TagComponent>(out var tags, factory) && _tags.HasTag(tags, _anchorable.Unstackable) &&
            _anchorable.AnyUnstackablesAnchoredAt(coordinates))
            return false;

        if (!prototype.TryComp<NodeContainerComponent>(out var container, factory))
            return true;

        Span<PipeDirection> directions = stackalloc PipeDirection[(int)AtmosPipeLayer.Quinary + 1];
        directions.Clear();
        foreach (var node in container.Nodes.Values)
        {
            if (node is not PipeNode pipe)
                continue;

            var layer = layers.PipeLayersLocked ? pipe.CurrentPipeLayer : layers.CurrentPipeLayer;
            directions[(int)layer] |= pipe.OriginalPipeDirection.RotatePipeDirection(rotation);
        }

        var tile = _map.TileIndicesFor(gridUid, grid, coordinates);
        foreach (var node in NodeHelpers.GetNodesInTile(_nodeContainerQuery, (gridUid, grid), tile, _map))
        {
            if (node is PipeNode { Deleting: false } other &&
                (directions[(int)other.CurrentPipeLayer] & other.CurrentPipeDirection) != 0)
                return false;
        }

        return true;
    }
}
