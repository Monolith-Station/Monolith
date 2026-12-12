/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server._CE.ZLevels.Gravity;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Destructible;
using Content.Shared.FixedPoint;
using Content.Shared.GameTicking;
using Content.Shared.Maps;
using Robust.Shared.Analyzers;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._CE.ZCollapse;

public sealed partial class CEZCollapseSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private CESharedZLevelsSystem _zLevel = default!;
    [Dependency] private ITileDefinitionManager _tileDefMan = default!;
    [Dependency] private SharedDestructibleSystem _destructible = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private IComponentFactory _compFactory = default!;

    [Dependency] private EntityQuery<CEGridStabilityComponent> _stabilityQuery = default!;
    [Dependency] private EntityQuery<CEGridStabilityCoreComponent> _coreQuery = default!;
    [Dependency] private EntityQuery<CEGridStabilitySupportComponent> _supportQuery = default!;
    [Dependency] private EntityQuery<MapGridComponent> _gridQuery = default!;
    [Dependency] private EntityQuery<CEZMapComponent> _zMapQuery = default!;
    [Dependency] private EntityQuery<CEZMapNetworkComponent> _zNetworkQuery = default!;
    [Dependency] private EntityQuery<TransformComponent> _xformQuery = default!;
    [Dependency] private EntityQuery<DamageableComponent> _damageableQuery = default!;
    [Dependency] private EntityQuery<MapComponent> _mapCompQuery = default!;

    private static readonly DamageSpecifier CollapseDamage = new()
    {
        DamageDict =
        {
            ["Blunt"] = FixedPoint2.New(1000),
            ["Structural"] = FixedPoint2.New(1000)
        },
    };

    private static readonly EntProtoId CollapseDustEffect = "CEDustTileEffect";
    private static readonly SoundSpecifier CollapseSound = new SoundPathSpecifier("/Audio/Magic/rumble.ogg");
    private const float CollapseDelayMinSeconds = 3f;
    private const float CollapseDelayMaxSeconds = 10f;
    private const int MaxCollapsesPerTick = 8;
    public const int LowestLevelSupportValue = 100;
    private const float DropImpulseMin = 0f;
    private const float DropImpulseMax = 1.5f;

    private readonly HashSet<EntityUid> _dirtyGrids = new();
    private HashSet<EntityUid> _pendingIndexScan = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
        SubscribeLocalEvent<CEGridStabilityCoreComponent, AnchorStateChangedEvent>(OnCoreAnchorChanged);
        SubscribeLocalEvent<CEGridStabilityCoreComponent, EntParentChangedMessage>(OnCoreReAnchor);
        SubscribeLocalEvent<CEGridStabilitySupportComponent, AnchorStateChangedEvent>(OnSupportAnchorChanged);
        SubscribeLocalEvent<CEGridStabilitySupportComponent, EntParentChangedMessage>(OnSupportReAnchor);
        SubscribeLocalEvent<CEGridStabilityComponent, TileChangedEvent>(OnTileChanged);
        SubscribeLocalEvent<CEGridStabilityComponent, MapInitEvent>(OnStabilityMapInit);
        SubscribeLocalEvent<CEGridStabilityComponent, GridSplitEvent>(OnGridSplit);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        ProcessPendingIndexScans();
        UpdateStability();
        ProcessPendingCollapses();
        PushDirtySnapshots();
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        StopStabilityWork();
        _dirtyGrids.Clear();
        _dirtyQueue.Clear();
        _pendingIndexScan.Clear();
    }

    private void MarkDirty(EntityUid gridUid)
    {
        if (_stabilityQuery.HasComponent(gridUid) && _dirtyGrids.Add(gridUid))
            _dirtyQueue.Enqueue(gridUid);
    }

    private bool IsZCollapseEligible(EntityUid gridUid)
    {
        if (_stabilityQuery.HasComponent(gridUid))
            return true;

        if (!TryGetOwningMap(gridUid, out var mapUid) ||
            !_zMapQuery.TryGetComponent(mapUid, out var zMap) ||
            !_zNetworkQuery.TryGetComponent(zMap.NetworkUid, out var network))
            return false;

        return _zLevel.NetworkHasComponent<CEGridStabilityComponent>((zMap.NetworkUid, network)) ||
               _zLevel.NetworkHasComponent<CEAutoGridGravityComponent>((zMap.NetworkUid, network));
    }

    private bool IsLowestZLevel(EntityUid gridUid)
    {
        if (!TryGetOwningMap(gridUid, out var mapUid) ||
            !_zMapQuery.TryGetComponent(mapUid, out var zMap) ||
            !_zNetworkQuery.TryGetComponent(zMap.NetworkUid, out var network))
            return false;

        return zMap.Depth == network.SortedMin;
    }

    private bool HasImplicitGroundSupport(EntityUid uid, CEGridStabilityComponent comp) =>
        comp.SupportLowestLevel && comp.Cores.Count == 0 && IsLowestZLevel(uid);

    private bool TryGetOwningMap(EntityUid gridUid, out EntityUid mapUid)
    {
        mapUid = EntityUid.Invalid;
        if (!_xformQuery.TryGetComponent(gridUid, out var xform))
            return false;

        mapUid = xform.MapUid ?? EntityUid.Invalid;
        return mapUid.IsValid();
    }

    private bool TryGetParticipatingGrid(EntityUid mapUid, out EntityUid gridUid)
    {
        gridUid = default;
        if (!_mapCompQuery.TryGetComponent(mapUid, out var mapComp))
            return false;

        foreach (var grid in _map.GetAllGrids(mapComp.MapId))
        {
            if (_stabilityQuery.HasComponent(grid.Owner))
            {
                gridUid = grid.Owner;
                return true;
            }
        }

        return false;
    }

    private bool TryGetTileOnGrid(EntityUid gridUid, MapGridComponent grid, Vector2 worldPos, out Vector2i tile)
    {
        tile = default;
        if (!_xformQuery.TryGetComponent(gridUid, out var xform))
            return false;

        tile = _map.TileIndicesFor(gridUid, grid, new MapCoordinates(worldPos, xform.MapID));
        return true;
    }

    private void ProcessPendingIndexScans()
    {
        if (_pendingIndexScan.Count == 0)
            return;

        var toScan = _pendingIndexScan;
        _pendingIndexScan = new HashSet<EntityUid>();
        foreach (var gridUid in toScan)
        {
            if (!_stabilityQuery.TryGetComponent(gridUid, out var comp))
                continue;

            RescanGridIndex(gridUid, comp);
            MarkDirty(gridUid);
        }
    }

    private void RescanGridIndex(EntityUid gridUid, CEGridStabilityComponent comp)
    {
        comp.Cores.Clear();
        comp.Supports.Clear();
        var coreQuery = AllEntityQuery<CEGridStabilityCoreComponent, TransformComponent>();
        while (coreQuery.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid == gridUid && xform.Anchored)
                comp.Cores.Add(uid);
        }

        var supportQuery = AllEntityQuery<CEGridStabilitySupportComponent, TransformComponent>();
        while (supportQuery.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid == gridUid && xform.Anchored)
                comp.Supports.Add(uid);
        }
    }

    private List<EntityUid> GetColumn(EntityUid startGrid, Func<EntityUid, bool> participates)
    {
        bool TryGetNeighborGrid(EntityUid mapUid, out EntityUid gridUid)
        {
            gridUid = default;
            if (!_mapCompQuery.TryGetComponent(mapUid, out var mapComp))
                return false;

            foreach (var candidate in _map.GetAllGrids(mapComp.MapId))
            {
                if (!participates(candidate.Owner))
                    continue;

                gridUid = candidate.Owner;
                return true;
            }

            return false;
        }

        var above = new List<EntityUid>();
        if (TryGetOwningMap(startGrid, out var currentMap))
        {
            while (_zMapQuery.TryGetComponent(currentMap, out var zMap) &&
                   _zLevel.TryMapUp((currentMap, zMap), out var upMap) &&
                   TryGetNeighborGrid(upMap.Owner, out var upGrid))
            {
                above.Add(upGrid);
                currentMap = upMap.Owner;
            }
        }

        var below = new List<EntityUid>();
        if (TryGetOwningMap(startGrid, out currentMap))
        {
            while (_zMapQuery.TryGetComponent(currentMap, out var zMap) &&
                   _zLevel.TryMapDown((currentMap, zMap), out var downMap) &&
                   TryGetNeighborGrid(downMap.Owner, out var downGrid))
            {
                below.Add(downGrid);
                currentMap = downMap.Owner;
            }
        }

        above.Reverse();
        above.Add(startGrid);
        above.AddRange(below);
        return above;
    }

    private static void AddBridge(
        Dictionary<(EntityUid, Vector2i), List<((EntityUid Grid, Vector2i Tile) Node, int Strength, int Loss)>> bridges,
        (EntityUid, Vector2i) a,
        (EntityUid, Vector2i) b,
        int strength,
        int loss)
    {
        if (!bridges.TryGetValue(a, out var listA))
            bridges[a] = listA = new List<((EntityUid, Vector2i), int, int)>();
        listA.Add((b, strength, loss));
        if (!bridges.TryGetValue(b, out var listB))
            bridges[b] = listB = new List<((EntityUid, Vector2i), int, int)>();
        listB.Add((a, strength, loss));
    }

    private void ProcessPendingCollapses()
    {
        var budget = MaxCollapsesPerTick;
        var query = AllEntityQuery<CEGridStabilityComponent, MapGridComponent>();
        while (budget > 0 && query.MoveNext(out var gridUid, out var comp, out var grid))
        {
            if (comp.PendingCollapses.Count == 0 || IsPending(gridUid))
                continue;

            List<Vector2i>? due = null;
            foreach (var (tile, collapseAt) in comp.PendingCollapses)
            {
                if (collapseAt > _timing.CurTime)
                    continue;
                due ??= new List<Vector2i>();
                due.Add(tile);
                if (due.Count >= budget)
                    break;
            }

            if (due == null)
                continue;
            foreach (var tile in due)
            {
                comp.PendingCollapses.Remove(tile);
                CollapseTile(gridUid, grid, tile);
            }
            budget -= due.Count;
        }
    }

    private void CollapseTile(EntityUid gridUid, MapGridComponent grid, Vector2i tile)
    {
        if (!_map.TryGetTile(grid, tile, out var currentTile) || currentTile.IsEmpty)
            return;

        var tileDef = (ContentTileDefinition)_tileDefMan[currentTile.TypeId];
        if (tileDef.Indestructible)
            return;

        var collapseCoords = _map.GridTileToLocal(gridUid, grid, tile);
        SpawnAtPosition(CollapseDustEffect, collapseCoords);
        _audio.PlayPvs(CollapseSound, collapseCoords);
        DestroyAnchoredEntities(gridUid, grid, tile);
        DropTileItemBelow(gridUid, tile, tileDef);
        var nextTile = tileDef.BaseTurf is { } baseTurf ? new Tile(_tileDefMan[baseTurf].TileId) : Tile.Empty;
        _map.SetTile(gridUid, grid, tile, nextTile);
    }

    private void DropTileItemBelow(EntityUid gridUid, Vector2i tile, ContentTileDefinition tileDef)
    {
        var itemProto = tileDef.ItemDropPrototypeName;

        if (!TryGetOwningMap(gridUid, out var mapUid) ||
            !_zMapQuery.TryGetComponent(mapUid, out var zMap) ||
            !_zLevel.TryMapDown((mapUid, zMap), out var belowMap) ||
            !TryGetParticipatingGrid(belowMap.Owner, out var belowGridUid) ||
            !_gridQuery.TryGetComponent(belowGridUid, out var belowGrid))
            return;

        var item = Spawn(itemProto, _map.GridTileToLocal(belowGridUid, belowGrid, tile));
        _zLevel.SetZPosition(item, 0.9f);
        Transform(item).LocalRotation = _random.NextAngle();
        if (TryComp<PhysicsComponent>(item, out var physics))
            _physics.ApplyLinearImpulse(item, _random.NextVector2(DropImpulseMin, DropImpulseMax), body: physics);
    }

    private void DestroyAnchoredEntities(EntityUid gridUid, MapGridComponent grid, Vector2i tile)
    {
        var enumerator = _map.GetAnchoredEntitiesEnumerator(gridUid, grid, tile);
        List<EntityUid>? anchored = null;
        while (enumerator.MoveNext(out var ent))
        {
            anchored ??= new List<EntityUid>();
            anchored.Add(ent.Value);
        }

        if (anchored == null)
            return;
        foreach (var uid in anchored)
        {
            if (_damageableQuery.TryGetComponent(uid, out var damageable))
                _damageable.TryChangeDamage(uid, CollapseDamage, ignoreResistances: true, damageable: damageable, ignoreGlobalModifiers: true);
            _destructible.DestroyEntity(uid);
        }
    }
}
