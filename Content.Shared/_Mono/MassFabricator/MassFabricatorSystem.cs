using System.Numerics;
using System.Linq;
using Content.Shared.Materials;
using Content.Shared.SubFloor;
using Content.Shared.Input;
using Content.Shared.Examine;
using Robust.Shared.Configuration;
using Robust.Shared;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Hands.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Random.Helpers;
using Robust.Shared.Input.Binding;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;
using Content.Shared.Maps;
using Robust.Shared.Timing;
using Robust.Shared.Network;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.MassFabricator;

public enum MassFabricatorPlacementResult : byte
{
    Allowed,
    Invalid,
    OutOfLoad,
}

public abstract partial class MassFabricatorSystem : EntitySystem
{
    private const float ReturnStartSpeed = 2f;
    private const float ReturnAcceleration = 32f;
    private const float ReturnMaxSpeed = 20f;
    private const float ReturnRadius = 0.7f;

    [Dependency] private SharedMaterialStorageSystem _materials = default!;
    [Dependency] private SharedEyeSystem _eyes = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transforms = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private TileSystem _tiles = default!;
    [Dependency] private ITileDefinitionManager _tileDefinitions = default!;
    [Dependency] private MassFabricatorVisibilitySystem _visibility = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private SharedDoAfterSystem _printDoAfter = default!;
    [Dependency] private IConfigurationManager _eraseConfig = default!;
    [Dependency] private ExamineSystemShared _eraseExamine = default!;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(SharedDoAfterSystem));
        SubscribeLocalEvent<MassFabricatorComponent, UseInHandEvent>(OnUse);
        SubscribeLocalEvent<MassFabricatorViewComponent, ComponentShutdown>(OnViewShutdown);
        SubscribeLocalEvent<MassFabricatorComponent, ComponentShutdown>(OnFabricatorShutdown);
        SubscribeLocalEvent<MassFabricatorComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MassFabricatorHologramComponent, InteractUsingEvent>(OnPrint);
        SubscribeLocalEvent<MassFabricatorHologramComponent, RangedInteractEvent>(OnRangedPrint);
        SubscribeLocalEvent<MassFabricatorHologramComponent, MassFabricatorPrintDoAfterEvent>(OnPrintFinished);
        SubscribeLocalEvent<MassFabricatorHologramComponent, ComponentShutdown>(OnPlanShutdown);
        SubscribeAllEvent<MassFabricatorSelectEvent>(OnSelectRequest);
        SubscribeAllEvent<MassFabricatorPlaceEvent>(OnPlaceRequest);
        SubscribeAllEvent<MassFabricatorEraseEvent>(OnEraseRequest);
        CommandBinds.Builder
            .Bind(ContentKeyFunctions.EscapeContext, InputCmdHandler.FromDelegate(HandleReturn, handle: false, outsidePrediction: false))
            .Register<MassFabricatorSystem>();
    }

    public override void Shutdown()
    {
        CommandBinds.Unregister<MassFabricatorSystem>();
        base.Shutdown();
    }

    private void OnExamined(Entity<MassFabricatorComponent> ent, ref ExaminedEvent args)
    {
        var currentLoad = ent.Comp.BlueprintLoad;
        var load = ent.Comp.MaxBlueprintLoad > 0
            ? Math.Clamp((float) currentLoad / ent.Comp.MaxBlueprintLoad, 0f, 1f) : 0f;
        var loadColor = Color.InterpolateBetween(Color.FromHex("#379DFF"), Color.FromHex("#FF3B3B"),
            Math.Clamp((load - 0.75f) * 4f, 0f, 1f));
        using var group = args.PushGroup(nameof(MassFabricatorComponent));
        args.PushMarkup(Loc.GetString("mass-fabricator-examine-load",
            ("current", currentLoad), ("maximum", ent.Comp.MaxBlueprintLoad),
            ("color", loadColor.ToHex()), ("percent", $"{load * 100f:0}")));
        if (!TryComp<MaterialStorageComponent>(ent.Owner, out var storage))
            return;

        var materials = _materials.GetStoredMaterials((ent.Owner, storage));
        args.PushMarkup(Loc.GetString("mass-fabricator-examine-buffer",
            ("stored", $"{materials.Values.Sum():N0}"),
            ("capacity", storage.StorageLimit is { } limit ? $"{limit:N0}" : Loc.GetString("mass-fabricator-buffer-unlimited"))));
        if (materials.Count == 0)
            args.PushMarkup(Loc.GetString("mass-fabricator-examine-empty"));
        foreach (var (id, amount) in materials.OrderBy(pair => Loc.GetString(_prototypes.Index(pair.Key).Name)))
        {
            var material = _prototypes.Index(id);
            var name = Loc.GetString("mass-fabricator-display-name", ("name", Loc.GetString(material.Name)));
            var color = Color.InterpolateBetween(material.Color, Color.White, 0.4f);
            var line = Loc.GetString("mass-fabricator-examine-material",
                ("name", FormattedMessage.EscapeText(name)), ("color", color.ToHex()), ("amount", $"{amount:N0}"));
            args.PushMarkup(line);
        }
    }

    public bool TrySelectBlueprint(Entity<MassFabricatorComponent> ent,
        ProtoId<MassFabricatorBlueprintPrototype>? blueprint, string? target)
    {
        if (blueprint is { } id)
        {
            if (!ent.Comp.HasBlueprint(id) ||
                !_prototypes.TryIndex(id, out var selected) || !selected.HasTarget(target))
                return false;
        }
        else if (target != null)
            return false;

        ent.Comp.SelectedBlueprint = blueprint;
        ent.Comp.SelectedTarget = target;
        Dirty(ent.Owner, ent.Comp);
        return true;
    }

    public bool InPrintRange(EntityUid user, EntityUid plan) =>
        _transforms.InRange(Transform(user).Coordinates, Transform(plan).Coordinates,
            SharedInteractionSystem.InteractionRange);

    private bool TryStartPrintDoAfter(EntityUid user, Entity<MassFabricatorHologramComponent> plan, TimeSpan duration)
    {
        var ev = new MassFabricatorPrintDoAfterEvent();
        var args = new DoAfterArgs(EntityManager, user, duration, ev, plan.Owner, target: plan.Owner, used: plan.Comp.Fabricator)
        {
            NeedHand = true,
            BreakOnMove = true,
            MultiplyDelay = false,
            BlockDuplicate = true,
            CancelDuplicate = false,
        };
        if (!_printDoAfter.TryStartDoAfter(args, out var id))
            return false;

        plan.Comp.PrintStarted = ev.DoAfter.StartTime;
        plan.Comp.Printer = _printDoAfter.IsRunning(id) ? user : null;
        plan.Comp.PrintDuration = plan.Comp.Printer == null ? TimeSpan.Zero : ev.DoAfter.Args.Delay;
        return true;
    }

    private void OnPrint(Entity<MassFabricatorHologramComponent> ent, ref InteractUsingEvent args)
    {
        if (!args.Handled)
            args.Handled = TryPrint(ent, args.User, args.Used);
    }

    private void OnRangedPrint(Entity<MassFabricatorHologramComponent> ent, ref RangedInteractEvent args)
    {
        if (!args.Handled && ent.Comp.Kind == MassFabricatorBlueprintKind.Entity &&
            InPrintRange(args.UserUid, ent.Owner))
            args.Handled = TryPrint(ent, args.UserUid, args.UsedUid);
    }

    private bool TryPrint(Entity<MassFabricatorHologramComponent> ent, EntityUid user, EntityUid used)
    {
        if (ent.Comp.PrintState != MassFabricatorPrintState.Idle || used != ent.Comp.Fabricator ||
            !InPrintRange(user, ent.Owner) ||
            !TryComp<HandsComponent>(user, out var hands) || hands.ActiveHandEntity != used ||
            !_prototypes.TryIndex(ent.Comp.Blueprint, out var blueprint) ||
            blueprint.Kind != ent.Comp.Kind || !blueprint.HasTarget(ent.Comp.Target))
            return false;

        return StartPrint(ent, blueprint, user);
    }

    public bool CanRotatePlan(string target) =>
        !_prototypes.TryIndex<EntityPrototype>(target, out var proto) ||
        !proto.TryGetComponent<TransformComponent>(out var transform, Factory) || !transform.NoLocalRotation;

    private string? FloodGroup(string target) =>
        _prototypes.TryIndex<EntityPrototype>(target, out var proto) &&
        proto.TryGetComponent<MassFabricatorFloodFillComponent>(out var fill, Factory)
            ? fill.Group ?? target : null;

    private void StartNeighbors(Entity<MassFabricatorHologramComponent> completed, EntityUid grid, Vector2i index,
        string? group = null)
    {
        var source = completed.Comp;
        var fabricator = Comp<MassFabricatorComponent>(source.Fabricator);
        var neighbors = new Dictionary<Vector2i, Entity<MassFabricatorHologramComponent>>(4);
        var mapGrid = Comp<MapGridComponent>(grid);
        foreach (var uid in fabricator.Plans)
        {
            if (!TryComp<MassFabricatorHologramComponent>(uid, out var plan) ||
                plan.Kind != source.Kind || plan.PrintState != MassFabricatorPrintState.Idle)
                continue;

            Vector2i cell;
            if (group == null)
            {
                if (plan.BuildGrid != grid || plan.Blueprint != source.Blueprint || plan.Target != source.Target)
                    continue;
                cell = plan.Cell;
            }
            else
            {
                var transform = Transform(uid);
                if (transform.ParentUid != grid || FloodGroup(plan.Target) != group)
                    continue;
                cell = _maps.CoordinatesToTile(grid, mapGrid, transform.Coordinates);
            }

            if (Math.Abs(cell.X - index.X) + Math.Abs(cell.Y - index.Y) == 1)
                neighbors[cell] = (uid, plan);
        }

        foreach (var offset in BuildNeighbors)
        {
            if (!neighbors.TryGetValue(index + offset, out var neighbor) ||
                !_prototypes.TryIndex(neighbor.Comp.Blueprint, out var blueprint))
                continue;

            if (group == null)
            {
                var strength = Math.Max(neighbor.Comp.SupportStrength, source.SupportStrength - 1);
                if (strength <= 0)
                    continue;

                SetStrength(neighbor, strength);
                UpdateStructuralSupport(neighbor, true, true);
            }
            StartPrint(neighbor, blueprint, waveStart: source.PrintEnds);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_net.IsClient && !_timing.InPrediction)
            return;

        List<Entity<MassFabricatorHologramComponent>>? ready = null;
        var plans = EntityQueryEnumerator<MassFabricatorHologramComponent>();
        while (plans.MoveNext(out var uid, out var plan))
        {
            switch (plan.PrintState)
            {
                case MassFabricatorPrintState.Printing when _timing.CurTime >= plan.PrintEnds:
                    // only the printer and server run the manual do-after
                    if (plan.Printer == null || _net.IsClient && plan.Printer != _players.LocalEntity)
                        (ready ??= new()).Add((uid, plan));
                    break;
                case MassFabricatorPrintState.Fading when _timing.CurTime >= plan.FadeEnds:
                    QueueDel(uid);
                    break;
            }
        }

        if (ready != null)
            FinishPrints(ready);

        var finished = new List<EntityUid>();
        var views = EntityQueryEnumerator<MassFabricatorViewComponent>();
        while (views.MoveNext(out var user, out var view))
        {
            if (TryComp<MassFabricatorEyeComponent>(view.Eye, out var visual))
            {
                var position = _transforms.GetWorldPosition(user);
                var map = Transform(user).MapUid;
                if (visual.BodyPosition != position || visual.BodyMap != map)
                {
                    visual.BodyPosition = position;
                    visual.BodyMap = map;
                    Dirty(view.Eye, visual);
                }
            }

            if (view.Returning && UpdateReturn(user, view.Eye, frameTime, view.ReturnStartTick))
                finished.Add(user);
        }

        foreach (var user in finished)
            RemComp<MassFabricatorViewComponent>(user);
    }

    protected bool StartPrint(Entity<MassFabricatorHologramComponent> ent,
        MassFabricatorBlueprintPrototype blueprint, EntityUid? user = null, TimeSpan? waveStart = null)
    {
        if (ent.Comp.PrintState != MassFabricatorPrintState.Idle || EntityManager.IsQueuedForDeletion(ent.Owner) ||
            !TryComp<MassFabricatorComponent>(ent.Comp.Fabricator, out var fabricator) || !fabricator.HasBlueprint(blueprint.ID) ||
            !CanPrintCell(ent, fromWave: user == null))
            return false;

        var costs = blueprint.GetMaterials(ent.Comp.Target);
        var available = AvailableMaterials(ent.Comp.Fabricator);
        if (costs.Count == 0 || costs.Any(pair => pair.Value <= 0 ||
            available.GetValueOrDefault(pair.Key) < pair.Value))
            return false;

        var duration = TimeSpan.FromSeconds(blueprint.PrintDuration(fabricator.MaxBlueprintLoad));
        if (user is { } actor)
        {
            if (!TryStartPrintDoAfter(actor, ent, duration))
                return false;
        }
        else
        {
            ent.Comp.PrintStarted = waveStart ?? _timing.CurTime;
            ent.Comp.PrintDuration = duration;
            ent.Comp.Printer = null;
        }

        ent.Comp.ReservedMaterials = new(costs);
        foreach (var (material, amount) in costs)
            fabricator.ReservedMaterials[material] = fabricator.ReservedMaterials.GetValueOrDefault(material) + amount;
        Dirty(ent.Comp.Fabricator, fabricator);
        ent.Comp.PrintState = MassFabricatorPrintState.Printing;
        Dirty(ent.Owner, ent.Comp);
        return true;
    }

    private void OnPrintFinished(Entity<MassFabricatorHologramComponent> ent, ref MassFabricatorPrintDoAfterEvent args)
    {
        if (args.Handled || ent.Comp.PrintState != MassFabricatorPrintState.Printing ||
            ent.Comp.Printer != args.User || args.Used != ent.Comp.Fabricator)
            return;

        args.Handled = true;
        if (args.Cancelled)
            ResetPrint(ent);
        else
        {
            ent.Comp.PrintStarted = args.DoAfter.StartTime;
            ent.Comp.Printer = null;
            Dirty(ent);
        }
    }

    protected void ResetPrint(Entity<MassFabricatorHologramComponent> ent)
    {
        ReleaseMaterials(ent);
        ent.Comp.ReservedMaterials = new();
        ent.Comp.Printer = null;
        ent.Comp.PrintState = MassFabricatorPrintState.Idle;
        Dirty(ent.Owner, ent.Comp);
    }

    protected virtual bool RefreshWaveSupport(EntityUid grid, IEnumerable<Entity<MassFabricatorHologramComponent>> plans) =>
        !plans.Any(plan => plan.Comp.SupportPending);

    private void FinishPrints(List<Entity<MassFabricatorHologramComponent>> ready)
    {
        foreach (var group in ready.GroupBy(p => p.Comp.BuildGrid))
        {
            if (group.Key is not { } frame)
            {
                foreach (var plan in group)
                {
                    if (ValidatePrint(plan) && ConsumePlanMaterials(plan))
                    {
                        var transform = Transform(plan.Owner);
                        PredictedSpawnAttachedTo(plan.Comp.Target, transform.Coordinates, rotation: transform.LocalRotation);
                        if (FloodGroup(plan.Comp.Target) is { } flood && TryComp<MapGridComponent>(transform.ParentUid, out var parent))
                            StartNeighbors(plan, transform.ParentUid, _maps.CoordinatesToTile(parent.Owner, parent, transform.Coordinates), flood);
                    }
                }
                continue;
            }

            if (!TryComp<MapGridComponent>(frame, out var grid) || !RefreshWaveSupport(frame, group))
                continue;

            // the first tile mutation invalidates CE support for the entire grid.
            var changes = new List<(Vector2i, Tile)>();
            var completed = new List<Entity<MassFabricatorHologramComponent>>();
            foreach (var plan in group.OrderBy(p => p.Comp.Cell.Y).ThenBy(p => p.Comp.Cell.X))
            {
                if (!ValidatePrint(plan) || !ConsumePlanMaterials(plan))
                    continue;

                var tile = _prototypes.Index<ContentTileDefinition>(plan.Comp.Target);
                var cell = plan.Comp.Cell;
                changes.Add((cell, tile.Variants == 1
                    ? new Tile(tile.TileId)
                    : _tiles.GetVariantTile(tile, unchecked(cell.X * 73856093 ^ cell.Y * 19349663))));
                completed.Add(plan);
            }

            if (changes.Count == 0)
                continue;

            _maps.SetTiles(frame, grid, changes);
            foreach (var plan in completed)
            {
                AdvanceBuildSupport(plan, frame);
                StartNeighbors(plan, frame, plan.Comp.Cell);
            }
        }
    }

    private bool ValidatePrint(Entity<MassFabricatorHologramComponent> ent)
    {
        if (EntityManager.IsQueuedForDeletion(ent.Owner) || ent.Comp.PrintState != MassFabricatorPrintState.Printing)
            return false;

        if (!TryComp<MassFabricatorComponent>(ent.Comp.Fabricator, out var fabricator))
        {
            if (_net.IsServer)
                ResetPrint(ent);
            return false;
        }

        if (fabricator.HasBlueprint(ent.Comp.Blueprint) &&
            _prototypes.TryIndex(ent.Comp.Blueprint, out var blueprint) && blueprint.HasTarget(ent.Comp.Target) &&
            (ent.Comp.Kind == MassFabricatorBlueprintKind.Tile
                ? _prototypes.HasIndex<ContentTileDefinition>(ent.Comp.Target)
                : _prototypes.HasIndex<EntityPrototype>(ent.Comp.Target)) && CanPrintCell(ent, fromWave: true))
            return true;

        ResetPrint(ent);
        return false;
    }

    private bool ConsumePlanMaterials(Entity<MassFabricatorHologramComponent> plan)
    {
        if (plan.Comp.ReservedMaterials.Count == 0 ||
            !_materials.TryChangeMaterialAmount((plan.Comp.Fabricator, null),
                plan.Comp.ReservedMaterials.ToDictionary(pair => pair.Key, pair => -pair.Value)))
        {
            ResetPrint(plan);
            return false;
        }

        ReleaseMaterials(plan);
        ReleaseBlueprintLoad(plan);
        plan.Comp.ReservedMaterials = new();
        plan.Comp.PrintState = MassFabricatorPrintState.Fading;
        plan.Comp.Printer = null;
        Dirty(plan);
        return true;
    }

    public Dictionary<string, int> AvailableMaterials(EntityUid fabricator)
    {
        var available = _materials.GetStoredMaterials((fabricator, null))
            .ToDictionary(pair => pair.Key.Id, pair => pair.Value);
        if (!TryComp<MassFabricatorComponent>(fabricator, out var gun))
            return available;

        foreach (var (material, amount) in gun.ReservedMaterials)
            available[material] = available.GetValueOrDefault(material) - amount;

        return available;
    }

    private void HandleReturn(ICommonSession? session)
    {
        if (session?.AttachedEntity is not { } user ||
            !TryComp<EyeComponent>(user, out var component) || component.Target is not { } eye ||
            Prototype(eye)?.ID != "HZMassFabricatorEye" || !CanBeginReturn(user, eye))
            return;

        var view = Comp<MassFabricatorViewComponent>(user);
        view.Returning = true;
        view.ReturnStartTick = _timing.CurTick.Value;
        Dirty(user, view);
        BeginReturn(user, eye);
    }

    public bool TryGetPlacementCoordinates(EntityUid user, MassFabricatorBlueprintKind kind,
        EntityCoordinates requested, out EntityCoordinates coordinates)
    {
        coordinates = default;
        if (!requested.IsValid(EntityManager) ||
            GetPlacementGrid(user, kind, requested) is not { } grid ||
            !TryComp<MapGridComponent>(grid, out var mapGrid))
            return false;

        coordinates = _transforms.WithEntityId(requested, grid);
        if (kind == MassFabricatorBlueprintKind.Tile)
            coordinates = _maps.GridTileToLocal(grid, mapGrid, _maps.CoordinatesToTile(grid, mapGrid, coordinates));
        return true;
    }

    public MassFabricatorPlacementResult CanPlacePlan(EntityUid user, MassFabricatorBlueprintPrototype blueprint,
        string target, EntityCoordinates requested, double currentLoad, int maxLoad, IReadOnlySet<EntityCoordinates>? staged = null)
    {
        if (!TryGetPlacementCoordinates(user, blueprint.Kind, requested, out var coordinates) ||
            !blueprint.HasTarget(target) || blueprint.Load <= 0 || maxLoad <= 0 || blueprint.Load > maxLoad ||
            !(blueprint.Kind == MassFabricatorBlueprintKind.Tile && _prototypes.HasIndex<ContentTileDefinition>(target) ||
              blueprint.Kind == MassFabricatorBlueprintKind.Entity && _prototypes.HasIndex<EntityPrototype>(target)) ||
            !CanSeePlanPlacement(user, coordinates) ||
            blueprint.Kind == MassFabricatorBlueprintKind.Tile && !CanPlaceTile(user, coordinates, staged) ||
            blueprint.Kind == MassFabricatorBlueprintKind.Entity && !CanPlacePlanOnTile(coordinates, target))
            return MassFabricatorPlacementResult.Invalid;

        return currentLoad + blueprint.Load > maxLoad
            ? MassFabricatorPlacementResult.OutOfLoad
            : MassFabricatorPlacementResult.Allowed;
    }

    protected bool CanModifyPlans(EntityUid user, EntityUid gun) =>
        TryComp<MassFabricatorViewComponent>(user, out var view) && !view.Returning &&
        view.Fabricator == gun && TryComp<HandsComponent>(user, out var hands) &&
        hands.ActiveHandEntity == gun;
    protected virtual void OnPlanCreated(Entity<MassFabricatorHologramComponent> plan) { }
    protected virtual void OnPlacementRejected(EntityCoordinates coordinates, Angle rotation) { }

    private void OnSelectRequest(MassFabricatorSelectEvent message, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user ||
            !TryGetEntity(message.Fabricator, out var uid) || uid is not { } fabricator ||
            !CanModifyPlans(user, fabricator) ||
            !TryComp<MassFabricatorComponent>(fabricator, out var component))
            return;

        TrySelectBlueprint((fabricator, component), message.Blueprint, message.Target);
    }

    private void OnPlaceRequest(MassFabricatorPlaceEvent message, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user ||
            !TryGetEntity(message.Fabricator, out var uid) || uid is not { } gun ||
            !CanModifyPlans(user, gun) ||
            !TryComp<MassFabricatorComponent>(gun, out var component) ||
            !component.HasBlueprint(message.Blueprint) ||
            !_prototypes.TryIndex(message.Blueprint, out var blueprint) || !blueprint.HasTarget(message.Target))
            return;

        if (message.Coordinates is not { Length: > 0 and <= 256 })
            return;

        if (message.Coordinates.Length == 1)
            CreatePlan(user, (gun, component), blueprint, message.Target,
                GetCoordinates(message.Coordinates[0]), message.Rotation);
        else if (blueprint.Kind == MassFabricatorBlueprintKind.Tile)
        {
            var requested = message.Coordinates.Select(c => GetCoordinates(c));
            foreach (var cell in ConnectedTiles(user, requested))
                CreatePlan(user, (gun, component), blueprint, message.Target, cell, Angle.Zero);
        }

        if (_net.IsClient && blueprint.Kind == MassFabricatorBlueprintKind.Tile)
            PredictSupport(component);
    }

    public IEnumerable<EntityCoordinates> ConnectedTiles(EntityUid user, IEnumerable<EntityCoordinates> requested)
    {
        var pending = new HashSet<EntityCoordinates>();
        var connected = new HashSet<EntityCoordinates>();
        var queue = new Queue<EntityCoordinates>();
        foreach (var tile in requested)
        {
            if (!TryGetPlacementCoordinates(user, MassFabricatorBlueprintKind.Tile, tile, out var resolved) ||
                resolved.EntityId != tile.EntityId || !CanSeePlanPlacement(user, resolved))
                continue;

            if (!CanPlaceTile(user, resolved))
                pending.Add(resolved);
            else if (connected.Add(resolved))
                queue.Enqueue(resolved);
        }

        for (var count = 0; count < 256 && queue.TryDequeue(out var tile); count++)
        {
            yield return tile;
            var size = Comp<MapGridComponent>(tile.EntityId).TileSize;
            foreach (var offset in BuildNeighbors)
            {
                var next = tile.Offset((Vector2) offset * size);
                if (pending.Remove(next) && CanPlaceTile(user, next, connected) && connected.Add(next))
                    queue.Enqueue(next);
            }
        }
    }

    private void OnEraseRequest(MassFabricatorEraseEvent message, EntitySessionEventArgs args)
    {
        if (message.Plans is not { Length: <= 256 } || args.SenderSession.AttachedEntity is not { } user ||
            !TryGetEntity(message.Fabricator, out var uid) || uid is not { } gun ||
            !CanModifyPlans(user, gun) || !HasComp<MassFabricatorComponent>(gun))
            return;

        var range = _eraseConfig.GetCVar(CVars.NetMaxUpdateRange) * 0.5f;
        foreach (var netPlan in message.Plans)
            if (TryGetEntity(netPlan, out var planUid) && planUid is { } plan &&
                TryComp<MassFabricatorHologramComponent>(plan, out var hologram) &&
                hologram.Fabricator == gun &&
                CanEraseFromEditor(user, plan, range))
                ErasePlan(gun, (plan, hologram));

        if (_net.IsClient)
            PredictSupport(Comp<MassFabricatorComponent>(gun));
    }

    public bool CanEraseFromEditor(EntityUid user, EntityUid plan, float range)
    {
        var xform = Transform(plan);
        return xform.MapUid == Transform(user).MapUid
            ? _eraseExamine.InRangeUnOccluded(user, xform.Coordinates, range)
            : CanSeePlanPlacement(user, xform.Coordinates);
    }

    public EntityUid? CreatePlan(EntityUid user, Entity<MassFabricatorComponent> gun,
        MassFabricatorBlueprintPrototype blueprint, string target, EntityCoordinates requested, Angle rotation)
    {
        if (!TryGetPlacementCoordinates(user, blueprint.Kind, requested, out var coordinates))
            return null;

        var result = CanPlacePlan(user, blueprint, target, coordinates, gun.Comp.BlueprintLoad, gun.Comp.MaxBlueprintLoad);
        if (result != MassFabricatorPlacementResult.Allowed)
        {
            if (result == MassFabricatorPlacementResult.OutOfLoad)
                OnPlacementRejected(coordinates, rotation);
            return null;
        }

        var uid = PredictedSpawnAttachedTo("HZMassFabricatorHologram", coordinates,
            rotation: blueprint.Kind == MassFabricatorBlueprintKind.Entity && CanRotatePlan(target) ? rotation : Angle.Zero);
        var plan = Comp<MassFabricatorHologramComponent>(uid);
        plan.Blueprint = blueprint.ID;
        plan.Fabricator = gun.Owner;
        plan.Kind = blueprint.Kind;
        plan.Target = target;
        if (blueprint.Kind == MassFabricatorBlueprintKind.Tile)
        {
            plan.BuildGrid = coordinates.EntityId;
            var grid = Comp<MapGridComponent>(coordinates.EntityId);
            plan.Cell = _maps.CoordinatesToTile(grid.Owner, grid, coordinates);
            TryGetPlanSupport(user, (grid.Owner, grid), plan.Cell, out plan.SupportCell);
            if (TryComp<MassFabricatorSupportComponent>(user, out var support) && support.Grid == grid.Owner)
            {
                plan.SupportStrength = support.Sample(plan.Cell);
                plan.SupportPending = plan.SupportStrength < 0;
            }
        }
        Dirty(uid, plan);

        gun.Comp.Plans.Add(uid);
        gun.Comp.BlueprintLoad += blueprint.Load;
        Dirty(gun.Owner, gun.Comp);
        OnPlanCreated((uid, plan));
        return uid;
    }

    public bool ErasePlan(EntityUid gun, Entity<MassFabricatorHologramComponent> plan)
    {
        if (plan.Comp.Fabricator != gun || plan.Comp.PrintState == MassFabricatorPrintState.Fading)
            return false;

        if (plan.Comp.PrintState == MassFabricatorPrintState.Printing)
            ResetPrint(plan);
        ReleasePlan(plan);
        QueueDel(plan.Owner);
        return true;
    }

    private void OnPlanShutdown(Entity<MassFabricatorHologramComponent> ent, ref ComponentShutdown args)
    {
        if (!_timing.ApplyingState)
            ReleasePlan(ent);
    }

    private void ReleasePlan(Entity<MassFabricatorHologramComponent> ent)
    {
        if (Deleted(ent.Comp.Fabricator) ||
            !TryComp<MassFabricatorComponent>(ent.Comp.Fabricator, out var gun))
            return;

        var removed = gun.Plans.Remove(ent.Owner);
        if (removed)
        {
            ReleaseBlueprintLoad(ent);
            ReleaseMaterials(ent);
            Dirty(ent.Comp.Fabricator, gun);
        }
    }

    private void ReleaseBlueprintLoad(Entity<MassFabricatorHologramComponent> plan)
    {
        if (plan.Comp.LoadReleased ||
            !TryComp<MassFabricatorComponent>(plan.Comp.Fabricator, out var gun) ||
            !_prototypes.TryIndex(plan.Comp.Blueprint, out var blueprint))
            return;

        gun.BlueprintLoad = Math.Max(0, gun.BlueprintLoad - blueprint.Load);
        plan.Comp.LoadReleased = true;
        Dirty(plan.Comp.Fabricator, gun);
        Dirty(plan.Owner, plan.Comp);
    }

    private void ReleaseMaterials(Entity<MassFabricatorHologramComponent> plan)
    {
        if (!TryComp<MassFabricatorComponent>(plan.Comp.Fabricator, out var gun))
            return;

        foreach (var (material, amount) in plan.Comp.ReservedMaterials)
        {
            var remaining = gun.ReservedMaterials.GetValueOrDefault(material) - amount;
            if (remaining > 0)
                gun.ReservedMaterials[material] = remaining;
            else
                gun.ReservedMaterials.Remove(material);
        }
        Dirty(plan.Comp.Fabricator, gun);
    }

    public bool CanPlaceTile(EntityUid user, EntityCoordinates coordinates, IReadOnlySet<EntityCoordinates>? staged = null)
    {
        if (!coordinates.IsValid(EntityManager) ||
            _transforms.GetGrid(coordinates) is not { } grid ||
            !TryComp<MapGridComponent>(grid, out var mapGrid))
            return false;

        var cell = _maps.CoordinatesToTile(grid, mapGrid, coordinates);
        var plans = EntityQueryEnumerator<MassFabricatorHologramComponent>();
        while (plans.MoveNext(out var uid, out var plan))
        {
            if (!EntityManager.IsQueuedForDeletion(uid) && plan.PrintState != MassFabricatorPrintState.Fading &&
                plan.BuildGrid == grid && plan.Cell == cell)
                return false;
        }

        return TryGetPlanSupport(user, (grid, mapGrid), cell, out _, staged) &&
               !OverlapsForeignGrid((grid, mapGrid), cell);
    }

    public bool CanPlacePlanOnTile(EntityCoordinates coordinates, string target, bool checkPlans = true)
    {
        if (_transforms.GetGrid(coordinates) is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return false;

        var tile = _maps.GetTileRef(grid, mapGrid, coordinates);
        if (tile.Tile.IsEmpty)
            return false;
        if (FloodGroup(target) is not { } group)
            return true;

        if (HasComp<SubFloorHideComponent>(new EntProtoId(target)) &&
            _tileDefinitions[tile.Tile.TypeId] is not ContentTileDefinition { IsSubFloor: true, Sturdy: true })
            return false;

        var anchored = _maps.GetAnchoredEntitiesEnumerator(grid, mapGrid, tile.GridIndices);
        while (anchored.MoveNext(out var uid))
        {
            if (TryComp<MassFabricatorFloodFillComponent>(uid, out var fill) && (fill.Group ?? Prototype(uid.Value)?.ID) == group)
                return false;
        }

        if (!checkPlans)
            return true;

        var plans = EntityQueryEnumerator<MassFabricatorHologramComponent, TransformComponent>();
        while (plans.MoveNext(out var uid, out var plan, out var transform))
        {
            if (plan.Kind == MassFabricatorBlueprintKind.Entity && transform.ParentUid == grid &&
                plan.PrintState != MassFabricatorPrintState.Fading && !EntityManager.IsQueuedForDeletion(uid) &&
                _maps.CoordinatesToTile(grid, mapGrid, transform.Coordinates) == tile.GridIndices && FloodGroup(plan.Target) == group)
                return false;
        }

        return true;
    }

    public bool CanSeePlanPlacement(EntityUid user, EntityCoordinates coordinates)
    {
        var targetMap = _transforms.GetMap(coordinates);
        if (!CanTargetBuildLayer(user, targetMap))
            return false;

        if (_transforms.GetGrid(coordinates) is { } grid &&
            TryComp<BroadphaseComponent>(grid, out var broadphase) &&
            TryComp<MapGridComponent>(grid, out var mapGrid))
            return _visibility.CanSee(user, (grid, broadphase, mapGrid), coordinates, allowUpperLayer: true);

        var userMap = Transform(user).MapID;
        var target = _transforms.ToMapCoordinates(coordinates);
        var range = _eraseConfig.GetCVar(CVars.NetMaxUpdateRange) * 0.5f;
        return userMap == target.MapId &&
               Vector2.DistanceSquared(_transforms.GetWorldPosition(user), target.Position) <= range * range;
    }

    private bool CanBeginReturn(EntityUid user, EntityUid eye) =>
        TryComp<MassFabricatorViewComponent>(user, out var view) && view.Eye == eye && !view.Returning;

    private void OnUse(Entity<MassFabricatorComponent> ent, ref UseInHandEvent args)
    {
        if (!_net.IsClient && !HasComp<ActorComponent>(args.User))
            return;

        StartView(ent, ref args);
    }

    protected EntityUid? StartView(Entity<MassFabricatorComponent> ent, ref UseInHandEvent args)
    {
        if (args.Handled || HasComp<MassFabricatorViewComponent>(args.User) ||
            HasComp<RelayInputMoverComponent>(args.User))
            return null;

        var eye = PredictedSpawnAtPosition("HZMassFabricatorEye", Transform(args.User).Coordinates);
        var visual = Comp<MassFabricatorEyeComponent>(eye);
        visual.User = args.User;
        visual.Color = ent.Comp.EyeColor;
        visual.BodyPosition = _transforms.GetWorldPosition(args.User);
        visual.BodyMap = Transform(args.User).MapUid;
        Dirty(eye, visual);

        var seed = SharedRandomExtensions.HashCodeCombine((int) _timing.CurTick.Value,
            GetNetEntity(args.User).Id, GetNetEntity(ent.Owner).Id);
        var angle = (float) (new System.Random(seed).NextDouble() * Math.Tau);
        _physics.SetLinearVelocity(eye, new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 50f);

        _eyes.SetDrawFov(args.User, false);
        _eyes.SetTarget(args.User, eye);
        _mover.SetRelay(args.User, eye);
        var view = EnsureComp<MassFabricatorViewComponent>(args.User);
        view.Eye = eye;
        view.Fabricator = ent.Owner;
        Dirty(args.User, view);
        args.Handled = true;
        return eye;
    }

    protected void BeginReturn(EntityUid user, EntityUid eye)
    {
        RemComp<MobMoverComponent>(eye);
        var delta = _transforms.GetWorldPosition(user) - _transforms.GetWorldPosition(eye);
        if (delta.LengthSquared() > 0f)
            _physics.SetLinearVelocity(eye, Vector2.Normalize(delta) * ReturnStartSpeed);
    }

    protected bool UpdateReturn(EntityUid user, EntityUid eye, float frameTime, uint startTick)
    {
        if (Deleted(eye) || Transform(user).MapID != Transform(eye).MapID)
            return true;

        var destination = _transforms.GetWorldPosition(user);
        var delta = destination - _transforms.GetWorldPosition(eye);
        var distance = delta.Length();
        var elapsed = (_timing.CurTick.Value - startTick) * _timing.TickPeriod.TotalSeconds;
        var speed = MathF.Min(ReturnMaxSpeed, ReturnStartSpeed + ReturnAcceleration * (float) elapsed);
        if (distance <= ReturnRadius + speed * frameTime)
        {
            _transforms.SetWorldPosition(eye, destination);
            return true;
        }

        _physics.SetLinearVelocity(eye, delta / distance * speed);
        return false;
    }

    private void OnViewShutdown(Entity<MassFabricatorViewComponent> ent, ref ComponentShutdown args)
    {
        if (_timing.ApplyingState)
            return;

        if (_net.IsServer)
            RemCompDeferred<MassFabricatorSupportComponent>(ent.Owner);
        _eyes.SetTarget(ent.Owner, null);
        RemComp<RelayInputMoverComponent>(ent.Owner);
        _eyes.SetDrawFov(ent.Owner, true);
        if (!Deleted(ent.Comp.Eye))
            PredictedQueueDel(ent.Comp.Eye);
    }

    private void OnFabricatorShutdown(Entity<MassFabricatorComponent> ent, ref ComponentShutdown args)
    {
        if (_timing.ApplyingState)
            return;

        foreach (var plan in ent.Comp.Plans)
        {
            if (Exists(plan))
                PredictedQueueDel(plan);
        }

        var views = EntityQueryEnumerator<MassFabricatorViewComponent>();
        while (views.MoveNext(out var user, out var view))
        {
            if (view.Fabricator == ent.Owner)
                RemComp<MassFabricatorViewComponent>(user);
        }
    }
}
