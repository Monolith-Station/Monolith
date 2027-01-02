using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Shared.Access.Systems;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.StationRecords;
using Content.Shared.Tag;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.NPC.Pathfinding;

[RegisterComponent]
public sealed partial class ExpeditionHazardComponent : Component
{
    [DataField]
    public ProtoId<TagPrototype>? Bridge;
}

public sealed partial class PathfindingSystem
{
    [Dependency] private TagSystem _tags = default!;

    [Dependency] private AccessReaderSystem _accessReader = default!;
    [Dependency] private SharedDoorSystem _doors = default!;

    private void ConfigureExpeditionPath(EntityUid uid, PathRequest request)
    {
        if ((request.Flags & PathFlags.AvoidHazards) == 0 || !TryComp<ExpeditionSoldierComponent>(uid, out var soldier))
            return;

        request.Diameter = 2 * soldier.PathClearance;
        if (soldier.BlockedStep(_timing.CurTime) is { } step)
        {
            request.BlockedStep = step;
            request.DetourCost = soldier.DetourCost;
        }
        const PathFlags openDoor = PathFlags.Interact | PathFlags.Access;
        if ((request.Flags & openDoor) == openDoor)
            request.AccessTags = _accessReader.FindAccessTags(uid);
    }

    private bool CanUseDoor(PathRequest request, PathPoly node, bool restricted)
    {
        if (request.AccessTags == null)
            return !restricted;
        if (!_gridQuery.TryGetComponent(node.GraphUid, out var floor))
            return false;

        foreach (var uid in _maps.GetAnchoredEntities(node.GraphUid, floor, node.Box.Center.Floored()))
        {
            if (!_doorQuery.TryGetComponent(uid, out var door))
                continue;
            if (door.State is DoorState.Open or DoorState.Opening)
                return true;
            if (door.State != DoorState.Closed || !door.ClickOpen ||
                TryComp<DoorBoltComponent>(uid, out var bolts) && _doors.IsBolted(uid, bolts) ||
                TryComp<AirlockComponent>(uid, out var airlock) && !airlock.Powered)
                return false;
            return !restricted || _accessQuery.TryGetComponent(uid, out var reader) &&
                _accessReader.IsAllowed(request.AccessTags, Array.Empty<StationRecordKey>(), uid, reader);
        }
        return false;
    }

    internal static float PatrolScore(Vector2 origin, Vector2 point, Vector2 goal, Vector2? previous, float progress)
    {
        var distance = Vector2.Distance(point, goal);
        if (progress <= 0 || distance < progress)
            return distance;

        var travel = Vector2.Distance(origin, point);
        var score = distance + Math.Max(0, Vector2.Distance(origin, goal) - travel);
        if (travel < progress || previous is { } last && Vector2.DistanceSquared(last, point) < progress * progress)
            score += progress;
        return score;
    }

    private void OnBridgeAnchorChanged(Entity<TagComponent> ent, ref AnchorStateChangedEvent args)
    {
        var xform = args.Transform;
        if (xform.GridUid is not { } grid || xform.ParentUid != grid ||
            !TryComp<GridPathfindingComponent>(grid, out var paths) || Count<ExpeditionHazardComponent>() == 0)
            return;

        var origin = GetOrigin(xform.LocalPosition);
        if (!paths.Chunks.ContainsKey(origin) || paths.DirtyChunks.Contains(origin) ||
            !TryComp<MapGridComponent>(grid, out var floor))
            return;

        var tile = _maps.TileIndicesFor(grid, floor, xform.Coordinates);
        foreach (var uid in _maps.GetAnchoredEntities(grid, floor, tile))
        {
            if (TryComp<ExpeditionHazardComponent>(uid, out var hazard) && hazard.Bridge is { } bridge && _tags.HasTag(ent.Comp, bridge))
            {
                QueueChunk((grid, paths), origin, true);
                return;
            }
        }
    }

    internal bool HazardousTile(EntityUid grid, MapGridComponent floor, Vector2i tile)
    {
        if (Count<ExpeditionHazardComponent>() == 0)
            return false;

        foreach (var uid in _maps.GetAnchoredEntities(grid, floor, tile))
        {
            if (!TryComp<ExpeditionHazardComponent>(uid, out var hazard))
                continue;
            if (hazard.Bridge is not { } bridge)
                return true;

            var covered = false;
            foreach (var cover in _maps.GetAnchoredEntities(grid, floor, tile))
            {
                if (!_tags.HasTag(cover, bridge))
                    continue;
                covered = true;
                break;
            }
            if (!covered)
                return true;
        }
        return false;
    }

    internal bool ClearDistrictPaths(EntityUid map)
    {
        if (!TryComp<GridPathfindingComponent>(map, out var grid))
            return true;

        if (grid.RetiringChunks == null)
        {
            if (!MetaData(map).EntityPaused || grid.PortalLookup.Count != 0)
                return true;

            grid.RetiringChunks = new Queue<Vector2i>(grid.Chunks.Keys);
            grid.DirtyChunks.Clear();
            grid.RebuildOrder.Clear();
        }

        for (var i = 0; i < ChunkBatchSize && grid.RetiringChunks.TryDequeue(out var origin); i++)
        {
            if (!grid.Chunks.Remove(origin, out var chunk))
                continue;

            foreach (var tile in chunk.Polygons)
                ClearTilePolys(tile);
        }

        return grid.RetiringChunks.Count == 0;
    }
}
