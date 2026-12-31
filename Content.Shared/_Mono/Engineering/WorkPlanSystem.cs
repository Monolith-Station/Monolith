using System.Numerics;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.ActionBlocker;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared._Mono.Engineering;

public sealed partial class WorkPlanSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedChargesSystem _charges = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private RCDSystem _rcd = default!;
    [Dependency] private SharedShipRepairSystem _repair = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<WorkPlannerComponent, AfterInteractEvent>(OnClick, before: [typeof(RCDSystem), typeof(SharedShipRepairSystem)]);
        if (_net.IsServer)
        {
            SubscribeLocalEvent<WorkPlannerComponent, MieyoModesEvent>(OnModes);
            SubscribeLocalEvent<WorkPlannerComponent, MieyoSelectedEvent>(OnSelected);
        }
    }

    private string Label(WorkPattern pattern) => Loc.GetString(pattern switch
    {
        WorkPattern.Line => "mmc-plan-line",
        WorkPattern.Perimeter => "mmc-plan-perimeter",
        WorkPattern.Fill => "mmc-plan-fill",
        WorkPattern.HorizontalFirst => "mmc-plan-horizontal",
        WorkPattern.VerticalFirst => "mmc-plan-vertical",
        _ => "mmc-plan-seal",
    });

    private void OnModes(Entity<WorkPlannerComponent> ent, ref MieyoModesEvent args)
    {
        TryComp<WorkPlanComponent>(args.User, out var plan);
        if (plan != null && plan.Tool != ent.Owner)
            return;
        if (plan is { Executing: true })
        {
            args.Options.Add(MieyoMode.Cancel);
            return;
        }
        args.Active = plan?.Pattern switch
        {
            WorkPattern.Line => MieyoMode.Line,
            WorkPattern.Perimeter => MieyoMode.Perimeter,
            WorkPattern.Fill => MieyoMode.Fill,
            WorkPattern.HorizontalFirst => MieyoMode.Horizontal,
            WorkPattern.VerticalFirst => MieyoMode.Vertical,
            WorkPattern.Seal => MieyoMode.Seal,
            _ => MieyoMode.Single,
        };
        TryComp<WorkQueueComponent>(args.User, out var queue);
        if (queue == null && plan?.Ready != true)
            args.Options.Add(MieyoMode.Single);
        if (ent.Comp.Straight != null)
            args.Options.AddRange([MieyoMode.Horizontal, MieyoMode.Vertical]);
        else
            args.Options.AddRange([MieyoMode.Line, MieyoMode.Perimeter, MieyoMode.Fill]);
        if (ent.Comp.Seal != null && queue == null)
            args.Options.Add(MieyoMode.Seal);
        if (plan is { Ready: true })
        {
            if ((queue?.Batches.Count ?? 0) + 1 < ent.Comp.MaxPlans)
                args.Options.Add(MieyoMode.Add);
            args.Options.Add(MieyoMode.Start);
        }
        if (queue is { Batches.Count: > 0 })
            args.Options.Add(MieyoMode.Undo);
        if (queue != null || plan?.Ready == true)
            args.Options.Add(MieyoMode.Cancel);
    }

    private void Announce(EntityUid user, Entity<WorkPlannerComponent> tool, WorkPlanComponent plan)
    {
        _audio.PlayEntity(tool.Comp.ModeSound, user, user);
        var prompt = plan.Pattern == WorkPattern.Seal ? "mmc-plan-breach" : plan.Tiles.Count == 0 ? "mmc-plan-origin" : "mmc-plan-end";
        _popup.PopupEntity(Loc.GetString("mmc-plan-mode", ("mode", Label(plan.Pattern)), ("prompt", Loc.GetString(prompt))), user, user);
    }

    private void OnSelected(Entity<WorkPlannerComponent> ent, ref MieyoSelectedEvent args)
    {
        var user = args.User;
        TryComp<WorkPlanComponent>(user, out var plan);
        if (plan != null)
        {
            switch (args.Mode)
            {
                case MieyoMode.Single:
                case MieyoMode.Cancel:
                    Stop(user, plan);
                    _audio.PlayEntity(ent.Comp.ModeSound, user, user);
                    _popup.PopupEntity(Loc.GetString("mmc-plan-single"), user, user);
                    return;
                case MieyoMode.Add:
                    AddBatch(user, ent, plan);
                    return;
                case MieyoMode.Start:
                    Start(user, ent.Comp, plan);
                    return;
                case MieyoMode.Undo:
                    Undo(user, plan, Comp<WorkQueueComponent>(user));
                    return;
            }
        }
        var pattern = args.Mode switch
        {
            MieyoMode.Line => WorkPattern.Line,
            MieyoMode.Perimeter => WorkPattern.Perimeter,
            MieyoMode.Fill => WorkPattern.Fill,
            MieyoMode.Horizontal => WorkPattern.HorizontalFirst,
            MieyoMode.Vertical => WorkPattern.VerticalFirst,
            _ => WorkPattern.Seal,
        };
        if (plan == null)
        {
            Begin(user, ent, pattern);
            return;
        }
        plan.Pattern = pattern;
        plan.Ready = false;
        if (pattern == WorkPattern.Seal)
        {
            plan.Grid = null;
            plan.Tiles.Clear();
        }
        else if (plan.Tiles.Count > 1)
            plan.Tiles.RemoveRange(1, plan.Tiles.Count - 1);
        Dirty(user, plan);
        Announce(user, ent, plan);
    }

    private void AddBatch(EntityUid user, Entity<WorkPlannerComponent> tool, WorkPlanComponent plan)
    {
        var queue = EnsureComp<WorkQueueComponent>(user);
        queue.Batches.Add(plan.Snapshot());
        plan.Tiles = new();
        plan.Covered = 0;
        plan.Ready = false;
        Dirty(user, queue);
        Dirty(user, plan);
        _audio.PlayEntity(tool.Comp.ConfirmSound, user, user);
        _popup.PopupEntity(Loc.GetString("mmc-plan-saved", ("count", queue.Batches.Count)), user, user);
    }

    private void Undo(EntityUid user, WorkPlanComponent plan, WorkQueueComponent queue)
    {
        plan.Load(queue.Batches[^1]);
        queue.Batches.RemoveAt(queue.Batches.Count - 1);
        if (queue.Batches.Count == 0)
            RemComp<WorkQueueComponent>(user);
        else
            Dirty(user, queue);
        Dirty(user, plan);
    }

    private void Start(EntityUid user, WorkPlannerComponent tool, WorkPlanComponent plan)
    {
        if (TryComp<RCDComponent>(plan.Tool, out var rcd))
            _rcd.SavePlanRecipe((plan.Tool, rcd), plan);
        if (TryComp<WorkQueueComponent>(user, out var queue))
        {
            queue.Batches.Add(plan.Snapshot());
            NextBatch(user, plan, queue);
        }
        plan.Executing = true;
        _audio.PlayEntity(tool.StartSound, user, user);
        Dirty(user, plan);
    }

    private void NextBatch(EntityUid user, WorkPlanComponent plan, WorkQueueComponent queue)
    {
        plan.Load(queue.Batches[0]);
        queue.Batches.RemoveAt(0);
        if (queue.Batches.Count == 0)
            RemComp<WorkQueueComponent>(user);
        else
            Dirty(user, queue);
    }

    private void Begin(EntityUid user, Entity<WorkPlannerComponent> tool, WorkPattern pattern)
    {
        if (HasComp<WorkPlanComponent>(user) || !_interaction.TryGetUsedEntity(user, out var used) || used != tool.Owner)
            return;
        var plan = AddComp<WorkPlanComponent>(user);
        plan.Tool = tool.Owner;
        plan.Pattern = pattern;
        if (TryComp<RCDComponent>(tool, out var rcd) && !_rcd.CapturePlan((tool, rcd), plan))
        {
            _popup.PopupEntity(Loc.GetString("mmc-plan-construction"), user, user);
            Stop(user, plan);
            return;
        }
        Dirty(user, plan);
        Announce(user, tool, plan);
    }

    private void OnClick(EntityUid uid, WorkPlannerComponent tool, AfterInteractEvent args)
    {
        var user = args.User;
        if (args.Handled || !TryComp<WorkPlanComponent>(user, out var plan) || plan.Tool != uid || plan.Dispatch)
            return;
        args.Handled = true;
        if (_net.IsClient || plan.Executing || !ResolveTile(user, plan, tool, args.ClickLocation, out var grid, out var tile))
            return;
        if (plan.Pattern == WorkPattern.Seal)
        {
            var ev = new SealBreachEvent(user, grid, tile);
            RaiseLocalEvent(uid, ref ev);
            Stop(user, plan);
            return;
        }
        if (plan.Grid != null && plan.Grid != grid)
            return;
        if (plan.Tiles.Count == 0)
        {
            if (TryComp<RCDComponent>(uid, out var device) && !_rcd.CapturePlan((uid, device), plan, args.ClickLocation))
            {
                _popup.PopupEntity(Loc.GetString("mmc-plan-construction"), user, user);
                return;
            }
            plan.Grid = grid;
            plan.Tiles.Add(tile);
            _audio.PlayEntity(tool.AnchorSound, user, user);
            Dirty(user, plan);
            _popup.PopupEntity(Loc.GetString("mmc-plan-end"), user, user);
            return;
        }
        if (plan.Ready && plan.Tiles.Contains(tile))
        {
            Start(user, tool, plan);
            return;
        }
        var start = plan.Tiles[0];
        var tiles = Trace(start, tile, plan.Pattern, tool.MaxTiles);
        if (tiles == null)
        {
            _popup.PopupEntity(Loc.GetString("mmc-plan-limit", ("count", tool.MaxTiles)), user, user);
            return;
        }
        plan.Tiles = tiles;
        TryComp<WorkQueueComponent>(user, out var queued);
        var cost = 0;
        if (TryComp<RCDComponent>(uid, out var rcd))
            cost = _rcd.GetPlanCost((uid, rcd), plan, tool, queued);
        else if (TryComp<ShipRepairToolComponent>(uid, out var srd))
        {
            foreach (var cell in tiles)
            {
                var estimate = _repair.EstimateRepair((uid, srd), grid, cell, out plan.Revision);
                if (estimate < 0)
                {
                    Stop(user, plan);
                    return;
                }
                cost += estimate;
            }
        }
        if (cost < 0)
        {
            Stop(user, plan);
            return;
        }
        plan.Ready = true;
        plan.Cost = cost;
        var count = tiles.Count;
        if (queued != null)
        {
            foreach (var batch in queued.Batches)
            {
                cost += batch.Cost;
                count += batch.Tiles.Count;
            }
        }
        _audio.PlayEntity(tool.ConfirmSound, user, user);
        Dirty(user, plan);
        _popup.PopupEntity(Loc.GetString("mmc-plan-preview", ("count", count), ("cost", cost)), user, user);
    }

    public bool ResolveTile(EntityUid user, WorkPlanComponent plan, WorkPlannerComponent tool, EntityCoordinates click,
        out EntityUid grid, out Vector2i tile)
    {
        grid = default;
        tile = default;
        if (!_transform.IsValid(click) || !Transform(user).Coordinates.TryDistance(EntityManager, click, out var distance) || distance > tool.PlanRange)
            return false;
        if (!HasComp<RCDComponent>(plan.Tool))
            return _repair.ResolvePlanTile(click, out grid, out tile);
        if (!_rcd.TryGetMapGridData(click, out var location))
            return false;
        grid = location.Value.GridUid;
        tile = location.Value.Position;
        return true;
    }

    public static List<Vector2i>? Trace(Vector2i start, Vector2i end, WorkPattern mode, int limit, List<Vector2i>? buffer = null)
    {
        limit = Math.Min(limit, 64);
        if (mode == WorkPattern.Seal)
            start = end;
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var w = Math.Abs(dx);
        var h = Math.Abs(dy);
        if (w >= limit || h >= limit)
            return null;
        var x = new Vector2i(Math.Sign(dx), 0);
        var y = new Vector2i(0, Math.Sign(dy));
        var tiles = buffer ?? new List<Vector2i>();
        tiles.Clear();
        tiles.Add(start);
        if (mode is WorkPattern.HorizontalFirst or WorkPattern.VerticalFirst)
        {
            if (w + h + 1 > limit)
                return null;
            if (mode == WorkPattern.VerticalFirst)
            {
                (w, h) = (h, w);
                (x, y) = (y, x);
            }
            for (var i = 0; i < w; i++)
                tiles.Add(tiles[^1] + x);
            for (var i = 0; i < h; i++)
                tiles.Add(tiles[^1] + y);
        }
        else if (mode == WorkPattern.Line || w == 0 || h == 0)
        {
            for (var i = 0; i < Math.Max(w, h); i++)
                tiles.Add(tiles[^1] + (w >= h ? x : y));
        }
        else
        {
            if ((mode == WorkPattern.Fill ? (w + 1) * (h + 1) : 2 * (w + h)) > limit)
                return null;
            for (var row = 0; row <= h; row++)
            {
                for (var col = 0; col <= w; col++)
                {
                    if (row == 0 && col == 0 || mode == WorkPattern.Perimeter && row != 0 && row != h && col != 0 && col != w)
                        continue;
                    tiles.Add(start + x * (row % 2 == 0 ? col : w - col) + y * row);
                }
            }
        }
        return tiles;
    }

    public override void Update(float frameTime)
    {
        if (_net.IsClient)
            return;
        var query = EntityQueryEnumerator<WorkPlanComponent>();
        while (query.MoveNext(out var user, out var plan))
        {
            if (plan.NextCheck > _clock.CurTime)
                continue;
            if (plan.Job != null && _doAfter.IsRunning(plan.Job))
                continue;
            if (!TryComp<WorkPlannerComponent>(plan.Tool, out var tool) || !_interaction.TryGetUsedEntity(user, out var used) ||
                used != plan.Tool || !_blocker.CanInteract(user, plan.Tool))
            {
                Stop(user, plan);
                continue;
            }
            if (!plan.Executing)
            {
                plan.NextCheck = _clock.CurTime + TimeSpan.FromSeconds(0.2);
                continue;
            }
            if (plan.Job != null)
            {
                var status = _doAfter.GetStatus(plan.Job);
                plan.Job = null;
                if (plan.StepSucceeded)
                {
                    plan.StepSucceeded = false;
                    Advance(user, plan);
                }
                else if (status == DoAfterStatus.Cancelled || plan.Recipe != null)
                {
                    plan.NextCheck = _clock.CurTime + TimeSpan.FromSeconds(0.3);
                    continue;
                }
            }
            if (plan.Finished || plan.Grid is not { } grid || !TryComp<MapGridComponent>(grid, out var map) ||
                Transform(grid).MapID != Transform(user).MapID)
            {
                Stop(user, plan);
                continue;
            }
            Dispatch(user, plan, tool, (grid, map));
        }
    }

    internal static int PickTile(List<Vector2i> tiles, ulong excluded, int last, Vector2 local, float tileSize)
    {
        var best = -1;
        var score = float.PositiveInfinity;
        for (var i = 0; i < tiles.Count; i++)
        {
            if ((excluded & (1UL << i)) != 0)
                continue;
            var center = ((Vector2) tiles[i] + new Vector2(0.5f)) * tileSize;
            var distance = Vector2.DistanceSquared(local, center);
            if (distance > SharedInteractionSystem.InteractionRangeSquared)
                continue;
            var delta = tiles[i] - tiles[last];
            if (Math.Abs(delta.X) + Math.Abs(delta.Y) > 1)
                distance += SharedInteractionSystem.InteractionRangeSquared;
            if (distance >= score)
                continue;
            best = i;
            score = distance;
        }
        return best;
    }

    private void Dispatch(EntityUid user, WorkPlanComponent plan, WorkPlannerComponent tool, Entity<MapGridComponent> grid)
    {
        var local = _transform.WithEntityId(Transform(user).Coordinates, grid.Owner).Position;
        var excluded = plan.Completed;
        var last = plan.Index;
        var reason = "mmc-plan-reach";
        TryComp<ShipRepairToolComponent>(plan.Tool, out var srd);
        TryComp<RCDComponent>(plan.Tool, out var rcd);
        while (true)
        {
            var index = PickTile(plan.Tiles, excluded, last, local, grid.Comp.TileSize);
            if (index < 0)
                break;
            excluded |= 1UL << index;
            var tile = plan.Tiles[index];
            if (srd != null)
            {
                var cost = _repair.EstimateRepair((plan.Tool, srd), grid.Owner, tile, out var revision, out var pending, out _, null);
                if (revision != plan.Revision || cost < 0)
                {
                    Stop(user, plan);
                    return;
                }
                if (!pending)
                {
                    plan.Index = index;
                    Advance(user, plan);
                    return;
                }
            }
            if (rcd != null)
            {
                var state = _rcd.CheckPlanTile(plan, grid, index);
                if (state == PlanTileState.Complete)
                {
                    plan.Index = index;
                    Advance(user, plan);
                    return;
                }
                if (state == PlanTileState.Blocked)
                {
                    reason = "mmc-plan-blocked";
                    continue;
                }
            }
            if (!Connected(grid, tile) || !_repair.CanReachPlanTile(user, grid, tile))
                continue;
            reason = "mmc-plan-blocked";
            if (rcd != null && _charges.IsEmpty(plan.Tool))
                continue;
            plan.Index = index;
            if (rcd != null && !_rcd.PreparePlanStep((plan.Tool, rcd), plan, tool))
                continue;
            var location = _map.GridTileToLocal(grid.Owner, grid.Comp, tile);
            var ev = new AfterInteractEvent(user, plan.Tool, null, location, true);
            plan.Dispatch = true;
            try
            {
                RaiseLocalEvent(plan.Tool, ev);
            }
            finally
            {
                plan.Dispatch = false;
            }
            if (plan.Job == null)
                continue;
            if (plan.Index != last || plan.Blocked)
                Dirty(user, plan);
            plan.Blocked = false;
            return;
        }
        plan.Index = last;
        if (!plan.Blocked)
            _popup.PopupEntity(Loc.GetString(reason), user, user);
        plan.Blocked = true;
        plan.NextCheck = _clock.CurTime + TimeSpan.FromSeconds(0.3);
    }

    private bool Connected(Entity<MapGridComponent> grid, Vector2i tile)
    {
        bool HasFloor(Vector2i cell) => !_map.GetTileRef(grid.Owner, grid.Comp, cell).Tile.IsEmpty;
        return HasFloor(tile) || HasFloor(tile + new Vector2i(1, 0)) || HasFloor(tile + new Vector2i(-1, 0)) ||
            HasFloor(tile + new Vector2i(0, 1)) || HasFloor(tile + new Vector2i(0, -1));
    }

    private void Advance(EntityUid user, WorkPlanComponent plan)
    {
        plan.Completed |= 1UL << plan.Index;
        if (plan.Finished && TryComp<WorkQueueComponent>(user, out var queue))
            NextBatch(user, plan, queue);
        Dirty(user, plan);
    }

    private void Stop(EntityUid user, WorkPlanComponent plan)
    {
        if (plan.Job != null)
            _doAfter.Cancel(plan.Job);
        if (TryComp<WorkPlannerComponent>(plan.Tool, out var settings) && TryComp<RCDComponent>(plan.Tool, out var rcd))
            _rcd.RestorePlanRecipe((plan.Tool, rcd), plan, settings);
        RemCompDeferred<WorkQueueComponent>(user);
        RemCompDeferred<WorkPlanComponent>(user);
    }
}

[ByRefEvent]
public record struct SealBreachEvent(EntityUid User, EntityUid Grid, Vector2i Tile);
