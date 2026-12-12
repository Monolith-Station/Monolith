using System.Linq;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;
using Content.Server._CE.ZCollapse;
using Content.Shared._Mono.MassFabricator;
using Content.Shared.Containers.ItemSlots;
using Robust.Server.Physics;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.MassFabricator;

public sealed partial class MassFabricatorSystem : Content.Shared._Mono.MassFabricator.MassFabricatorSystem
{
    [Dependency] private CEZCollapseSystem _collapse = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;

    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private IConfigurationManager _config = default!;
    private TimeSpan _nextSnapshot;

    private static readonly string[] ChipSlots = ["chip1", "chip2", "chip3"];

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(CEZCollapseSystem));
        SubscribeLocalEvent<PostGridSplitEvent>(OnGridSplit);
        SubscribeLocalEvent<MassFabricatorComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MassFabricatorComponent, EntInsertedIntoContainerMessage>(OnChipChanged);
        SubscribeLocalEvent<MassFabricatorComponent, EntRemovedFromContainerMessage>(OnChipChanged);
    }

    private void OnMapInit(Entity<MassFabricatorComponent> ent, ref MapInitEvent args) => RefreshChips(ent);

    private void OnChipChanged(Entity<MassFabricatorComponent> ent, ref EntInsertedIntoContainerMessage args) =>
        RefreshChips(ent);

    private void OnChipChanged(Entity<MassFabricatorComponent> ent, ref EntRemovedFromContainerMessage args) =>
        RefreshChips(ent);

    private void RefreshChips(Entity<MassFabricatorComponent> ent)
    {
        if (TerminatingOrDeleted(ent))
            return;

        var added = new HashSet<Robust.Shared.Prototypes.ProtoId<MassFabricatorBlueprintPrototype>>();
        foreach (var slot in ChipSlots)
        {
            if (TryComp<MassFabricatorBlueprintChipComponent>(_slots.GetItemOrNull(ent, slot), out var chip))
                added.UnionWith(chip.Blueprints);
        }

        if (ent.Comp.ChipBlueprints.SetEquals(added))
            return;

        ent.Comp.ChipBlueprints = added;
        if (ent.Comp.SelectedBlueprint is { } selected && !ent.Comp.HasBlueprint(selected))
            TrySelectBlueprint(ent, null, null);
        Dirty(ent);
    }

    protected override bool? HasStructuralSupport(EntityUid grid, Vector2i cell) =>
        _collapse.CanSupportTile(grid, cell);

    protected override bool RefreshWaveSupport(EntityUid grid, IEnumerable<Entity<MassFabricatorHologramComponent>> plans)
    {
        if (!RefreshStrengths(grid, plans))
            return false;

        foreach (var plan in plans)
        {
            var printable = plan.Comp.SupportStrength > 0;
            UpdateStructuralSupport(plan, printable, printable || !plan.Comp.Unsupported);
        }

        return true;
    }

    private bool RefreshStrengths(EntityUid grid, IEnumerable<Entity<MassFabricatorHologramComponent>> plans)
    {
        var seeds = _collapse.GetConstructionSeeds(grid, plans.Select(p => p.Comp.Cell).ToHashSet());
        foreach (var plan in plans)
        {
            if (plan.Comp.SupportPending != (seeds == null))
            {
                if (plan.Comp.SupportPending && plan.Comp.PrintState == MassFabricatorPrintState.Printing &&
                    _clock.CurTime > plan.Comp.PrintEnds)
                    plan.Comp.PrintDuration = _clock.CurTime - plan.Comp.PrintStarted;

                plan.Comp.SupportPending = seeds == null;
                Dirty(plan);
            }

            if (seeds != null)
                SetStrength(plan, seeds.GetValueOrDefault(plan.Comp.Cell));
        }

        return seeds != null;
    }

    private void RefreshEditorSupport()
    {
        var views = EntityQueryEnumerator<MassFabricatorViewComponent, TransformComponent>();
        while (views.MoveNext(out var user, out var view, out var transform))
        {
            if (view.Returning || transform.MapUid is not { } frame)
                continue;

            if (TryComp<CEZLevelViewerComponent>(user, out var viewer) && viewer.LookUp)
            {
                if (TryComp<CEZTransitMapComponent>(frame, out var transit) && transit.UpperMap is { } upper)
                    frame = upper;
                else if (_levels.TryMapUp(frame, out var above))
                    frame = above.Owner;
            }

            if (!TryComp<MapGridComponent>(frame, out var grid) || !HasComp<CEGridStabilityComponent>(frame))
            {
                RemCompDeferred<MassFabricatorSupportComponent>(user);
                continue;
            }

            var radius = Math.Clamp((int) Math.Ceiling(_config.GetCVar(CVars.NetMaxUpdateRange) / 2), 1, 32);
            var width = 2 * radius + 1;
            var center = new Robust.Shared.Map.MapCoordinates(_transform.GetWorldPosition(user), Transform(frame).MapID);
            var origin = _maps.TileIndicesFor(frame, grid, center) - new Vector2i(radius, radius);
            var cells = new HashSet<Vector2i>();
            for (var i = 0; i < width * width; i++)
                cells.Add(origin + new Vector2i(i % width, i / width));

            var seeds = _collapse.GetConstructionSeeds(frame, cells);
            var values = new int[width * width];
            for (var i = 0; i < values.Length; i++)
                values[i] = seeds?.GetValueOrDefault(origin + new Vector2i(i % width, i / width)) ?? -1;

            var data = EnsureComp<MassFabricatorSupportComponent>(user);
            if (data.Grid == frame && data.Origin == origin && data.Strengths.AsSpan().SequenceEqual(values))
                continue;

            data.Grid = frame;
            data.Origin = origin;
            data.Width = width;
            data.Strengths = values;
            Dirty(user, data);
        }
    }

    public override void Update(float frameTime)
    {
        if (_clock.CurTime >= _nextSnapshot)
        {
            _nextSnapshot = _clock.CurTime + TimeSpan.FromMilliseconds(250);
            RefreshEditorSupport();
            RefreshPlans();
        }

        base.Update(frameTime);
    }

    private void RefreshPlans()
    {
        var byGrid = new Dictionary<EntityUid, List<Entity<MassFabricatorHologramComponent>>>();
        var plans = EntityQueryEnumerator<MassFabricatorHologramComponent, TransformComponent>();
        while (plans.MoveNext(out var uid, out var plan, out var xform))
        {
            if (plan.BuildGrid is not { } frame || plan.PrintState == MassFabricatorPrintState.Fading ||
                EntityManager.IsQueuedForDeletion(uid))
                continue;

            if (!TryComp<MapGridComponent>(frame, out var grid) ||
                plan.SupportCell is { } support && (!_maps.TryGetTile(grid, support, out var tile) || tile.IsEmpty) ||
                OverlapsForeignGrid((frame, grid), plan.Cell))
            {
                ErasePlan(plan.Fabricator, (uid, plan));
                continue;
            }

            if (xform.ParentUid != frame)
                _transform.SetCoordinates(uid, _maps.GridTileToLocal(frame, grid, plan.Cell));

            if (!byGrid.TryGetValue(frame, out var onGrid))
                byGrid.Add(frame, onGrid = new());
            onGrid.Add((uid, plan));
        }

        foreach (var (frame, onGrid) in byGrid)
        {
            Entity<MapGridComponent> grid = (frame, Comp<MapGridComponent>(frame));
            if (!HasComp<MapComponent>(frame))
            {
                foreach (var group in onGrid.GroupBy(plan => plan.Comp.Fabricator))
                {
                    var connected = Reachable(group.Select(plan => plan.Comp.Cell), cell => HasPrintFooting(grid, cell));
                    foreach (var plan in group)
                        if (!connected.Contains(plan.Comp.Cell))
                            ErasePlan(plan.Comp.Fabricator, plan);
                }
                onGrid.RemoveAll(plan => EntityManager.IsQueuedForDeletion(plan.Owner));
            }

            if (onGrid.Count > 0 && RefreshStrengths(frame, onGrid))
                ResolveSupport(grid, onGrid);
        }
    }

    private void OnGridSplit(ref PostGridSplitEvent args)
    {
        var grid = Comp<MapGridComponent>(args.Grid);
        var plans = EntityQueryEnumerator<MassFabricatorHologramComponent>();
        while (plans.MoveNext(out var uid, out var plan))
        {
            if (plan.BuildGrid != args.OldGrid ||
                !_maps.TryGetTile(grid, plan.SupportCell ?? plan.Cell, out var tile) || tile.IsEmpty)
                continue;

            plan.BuildGrid = args.Grid;
            _transform.SetCoordinates(uid, _maps.GridTileToLocal(args.Grid, grid, plan.Cell));
            Dirty(uid, plan);
        }
    }
}
