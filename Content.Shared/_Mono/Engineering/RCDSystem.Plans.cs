using Content.Shared._Mono.Engineering;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.RCD.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared.RCD.Systems;

public partial class RCDSystem
{
    public bool CapturePlan(Entity<RCDComponent> tool, WorkPlanComponent plan, EntityCoordinates? anchor = null)
    {
        UpdateCachedPrototype(tool, tool.Comp);
        if (tool.Comp.CachedPrototype.Mode is not (RcdMode.ConstructObject or RcdMode.ConstructTile))
            return false;
        plan.Recipe = tool.Comp.ProtoId;
        plan.Layer = tool.Comp.PipeLayer;
        if (tool.Comp.IsRpd && plan.Layer == null && anchor is { } click && TryGetMapGridData(click, out var grid))
            plan.Layer = GetPipeLayer(tool.Comp, grid.Value);
        plan.Direction = tool.Comp.ConstructionDirection;
        return true;
    }

    public int GetPlanCost(Entity<RCDComponent> tool, WorkPlanComponent plan, WorkPlannerComponent settings, WorkQueueComponent? queue)
    {
        if (plan.Recipe is not { } recipe || plan.Grid is not { } grid || !TryComp<MapGridComponent>(grid, out var map))
            return -1;
        if (settings.Straight is { } straight && settings.Bend is { } bend &&
            (!tool.Comp.AvailablePrototypes.Contains(straight) || !tool.Comp.AvailablePrototypes.Contains(bend)))
            return -1;
        var cost = 0;
        plan.Covered = 0;
        for (var i = 0; i < plan.Tiles.Count; i++)
        {
            var direction = plan.Direction;
            var id = settings.Straight == null ? recipe : RouteDirection(plan.Tiles, i, out direction) ? settings.Bend : settings.Straight;
            if (id == null)
                return -1;
            var proto = _protoManager.Index(id.Value);
            var covered = queue == null ? null : QueuedCoverage(queue, settings, plan.Tiles[i], proto, direction, plan.Layer);
            if (covered ?? CheckPlanTile(plan, (grid, map), i) == PlanTileState.Complete)
            {
                plan.Covered |= 1UL << i;
                continue;
            }
            cost += proto.Cost;
        }
        return cost;
    }

    private bool? QueuedCoverage(WorkQueueComponent queue, WorkPlannerComponent settings, Vector2i tile,
        RCDPrototype recipe, Direction direction, AtmosPipeLayer? layer)
    {
        for (var i = queue.Batches.Count - 1; i >= 0; i--)
        {
            var batch = queue.Batches[i];
            var index = batch.Tiles.IndexOf(tile);
            if (index < 0)
                continue;
            if (recipe.Mode == RcdMode.ConstructTile)
            {
                if (batch.Recipe is { } previous && _protoManager.Index(previous) is { Mode: RcdMode.ConstructTile } floor)
                    return floor.Prototype == recipe.Prototype;
                continue;
            }
            var id = batch.Recipe;
            var facing = batch.Direction;
            if (settings.Straight != null)
            {
                if (batch.Layer != layer)
                    continue;
                id = RouteDirection(batch.Tiles, index, out facing) ? settings.Bend : settings.Straight;
            }
            if (id?.Id == recipe.ID && (recipe.Rotation != RcdRotation.User || facing == direction))
                return true;
        }
        return null;
    }

    public PlanTileState CheckPlanTile(WorkPlanComponent plan, Entity<MapGridComponent> grid, int index)
    {
        var tile = plan.Tiles[index];
        if (plan.Pattern is WorkPattern.HorizontalFirst or WorkPattern.VerticalFirst)
        {
            var bend = RouteDirection(plan.Tiles, index, out var direction);
            var ports = bend ? PipeDirection.SWBend : PipeDirection.Longitudinal;
            var check = new RpdPlanCheck(grid, tile, plan.Layer ?? AtmosPipeLayer.Primary,
                ports.RotatePipeDirection(direction.ToAngle().Theta));
            RaiseLocalEvent(ref check);
            return check.State;
        }
        if (plan.Recipe is not { } id)
            return PlanTileState.Blocked;
        var recipe = _protoManager.Index(id);
        if (recipe.Mode == RcdMode.ConstructTile)
            return _turf.GetContentTileDefinition(_mapSystem.GetTileRef(grid.Owner, grid.Comp, tile)).ID == recipe.Prototype
                ? PlanTileState.Complete : PlanTileState.Pending;
        foreach (var anchored in _mapSystem.GetAnchoredEntities(grid, tile))
        {
            if (MetaData(anchored).EntityPrototype?.ID == recipe.Prototype &&
                (recipe.Rotation != RcdRotation.User || Transform(anchored).LocalRotation.GetDir() == plan.Direction))
                return PlanTileState.Complete;
        }
        return PlanTileState.Pending;
    }

    public bool PreparePlanStep(Entity<RCDComponent> tool, WorkPlanComponent plan, WorkPlannerComponent settings)
    {
        if (tool.Comp.PipeLayer != plan.Layer)
        {
            tool.Comp.PipeLayer = plan.Layer;
            Dirty(tool);
        }
        if (settings.Straight is not { } straight || settings.Bend is not { } bend)
            return plan.Recipe is { } selected && SetPlanRecipe(tool, selected, plan.Direction);
        var recipe = RouteDirection(plan.Tiles, plan.Index, out var direction) ? bend : straight;
        return SetPlanRecipe(tool, recipe, direction);
    }

    public void SavePlanRecipe(Entity<RCDComponent> tool, WorkPlanComponent plan)
    {
        plan.RestoreRecipe = tool.Comp.ProtoId;
        plan.RestoreDirection = tool.Comp.ConstructionDirection;
        plan.RestoreLayer = tool.Comp.PipeLayer;
    }

    public void RestorePlanRecipe(Entity<RCDComponent> tool, WorkPlanComponent plan, WorkPlannerComponent settings)
    {
        if (plan.RestoreRecipe is not { } recipe)
            return;
        if (tool.Comp.PipeLayer != plan.RestoreLayer)
        {
            tool.Comp.PipeLayer = plan.RestoreLayer;
            Dirty(tool);
        }
        SetPlanRecipe(tool, recipe, plan.RestoreDirection);
    }

    private bool SetPlanRecipe(Entity<RCDComponent> tool, ProtoId<RCDPrototype> recipe, Direction direction)
    {
        if (!tool.Comp.AvailablePrototypes.Contains(recipe))
            return false;
        if (tool.Comp.ProtoId == recipe && tool.Comp.ConstructionDirection == direction)
            return true;
        tool.Comp.ProtoId = recipe;
        tool.Comp.ConstructionDirection = direction;
        UpdateCachedPrototype(tool, tool.Comp);
        Dirty(tool);
        return true;
    }

    public static bool RouteDirection(List<Vector2i> path, int index, out Direction direction)
    {
        var current = path[index];
        var prev = index > 0 ? path[index - 1] - current : Vector2i.Zero;
        var next = index + 1 < path.Count ? path[index + 1] - current : Vector2i.Zero;
        if (prev.X == 0 && next.X == 0 || prev.Y == 0 && next.Y == 0)
        {
            direction = prev.X == 0 && next.X == 0 ? Direction.South : Direction.East;
            return false;
        }
        var sum = prev + next;
        var ports = (sum.X > 0 ? PipeDirection.East : PipeDirection.West) |
                    (sum.Y > 0 ? PipeDirection.North : PipeDirection.South);
        direction = Direction.South;
        for (var i = 0; i < 4; i++)
        {
            var candidate = (Direction) (i * 2);
            if (PipeDirection.SWBend.RotatePipeDirection(candidate.ToAngle().Theta) == ports)
            {
                direction = candidate;
                break;
            }
        }
        return true;
    }
}

public enum PlanTileState : byte
{
    Pending,
    Complete,
    Blocked,
}

[ByRefEvent]
public record struct RpdPlanCheck(Entity<MapGridComponent> Grid, Vector2i Tile, AtmosPipeLayer Layer, PipeDirection Ports)
{
    public PlanTileState State;
}
