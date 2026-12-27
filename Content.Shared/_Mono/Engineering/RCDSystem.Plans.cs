using Content.Shared._Mono.Engineering;
using Content.Shared.Atmos;
using Content.Shared.RCD.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared.RCD.Systems;

public partial class RCDSystem
{
    public bool CapturePlan(Entity<RCDComponent> tool, WorkPlanComponent plan)
    {
        UpdateCachedPrototype(tool, tool.Comp);
        if (tool.Comp.CachedPrototype.Mode is not (RcdMode.ConstructObject or RcdMode.ConstructTile))
            return false;
        plan.Recipe = tool.Comp.ProtoId;
        plan.Layer = tool.Comp.PipeLayer;
        plan.Direction = tool.Comp.ConstructionDirection;
        return true;
    }

    public int GetPlanCost(Entity<RCDComponent> tool, WorkPlanComponent plan, WorkPlannerComponent settings)
    {
        if (plan.Recipe is not { } recipe)
            return -1;
        if (settings.Straight is not { } straight || settings.Bend is not { } bend)
            return _protoManager.Index(recipe).Cost * plan.Tiles.Count;
        if (!tool.Comp.AvailablePrototypes.Contains(straight) || !tool.Comp.AvailablePrototypes.Contains(bend))
            return -1;
        var cost = 0;
        for (var i = 0; i < plan.Tiles.Count; i++)
            cost += _protoManager.Index(RouteDirection(plan.Tiles, i, out _) ? bend : straight).Cost;
        return cost;
    }

    public bool AlreadyBuilt(WorkPlanComponent plan, Entity<MapGridComponent> grid, Vector2i tile)
    {
        if (plan.Recipe is not { } id || plan.Pattern is WorkPattern.HorizontalFirst or WorkPattern.VerticalFirst)
            return false;
        var recipe = _protoManager.Index(id);
        if (recipe.Mode == RcdMode.ConstructTile)
            return _turf.GetContentTileDefinition(_mapSystem.GetTileRef(grid.Owner, grid.Comp, tile)).ID == recipe.Prototype;
        foreach (var anchored in _mapSystem.GetAnchoredEntities(grid, tile))
        {
            if (MetaData(anchored).EntityPrototype?.ID == recipe.Prototype)
                return true;
        }
        return false;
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
