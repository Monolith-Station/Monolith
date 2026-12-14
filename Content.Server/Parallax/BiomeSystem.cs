// Mono - Refactored into smaller subsystems
using System.Numerics;
using Robust.Shared.Timing;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Decals;
using Content.Server.Shuttles.Events;
using Content.Server.Shuttles.Systems;
using Content.Shared.Ghost;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Tag;
using Microsoft.Extensions.ObjectPool;
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem : SharedBiomeSystem
{
    [Dependency] private IConfigurationManager _configManager = default!;
    [Dependency] private IConsoleHost _console = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private DecalSystem _decals = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ShuttleSystem _shuttles = default!;
    [Dependency] private TagSystem _tags = default!;

    private EntityQuery<BiomeComponent> _biomeQuery;
    private EntityQuery<FixturesComponent> _fixturesQuery;
    private EntityQuery<GhostComponent> _ghostQuery;
    private EntityQuery<TransformComponent> _xformQuery;

    private readonly HashSet<EntityUid> _handledEntities = new();
    private const float DefaultLoadRange = 16f;
    private float _loadRange = DefaultLoadRange;
    private static readonly ProtoId<TagPrototype> AllowBiomeLoadingTag = "AllowBiomeLoading";

    private ObjectPool<HashSet<Vector2i>> _tilePool =
        new DefaultObjectPool<HashSet<Vector2i>>(new SetPolicy<Vector2i>(), 256);

    private float _updateTimer = 0f;
    private const float UpdateInterval = 1f / 10f;

    [Dependency] private IGameTiming _biomeTiming = default!;

    /// <summary>
    /// Load area for chunks containing tiles, decals etc.
    /// </summary>
    private Box2 _loadArea = new(-DefaultLoadRange, -DefaultLoadRange, DefaultLoadRange, DefaultLoadRange);

    private readonly Dictionary<BiomeComponent, Dictionary<Vector2i, float>> _activeChunks = new();

    private readonly Dictionary<BiomeComponent,
        Dictionary<string, HashSet<Vector2i>>> _markerChunks = new();

    public override void Initialize()
    {
        base.Initialize();
        Log.Level = LogLevel.Debug;
        _biomeQuery = GetEntityQuery<BiomeComponent>();
        _fixturesQuery = GetEntityQuery<FixturesComponent>();
        _ghostQuery = GetEntityQuery<GhostComponent>();
        _xformQuery = GetEntityQuery<TransformComponent>();
        SubscribeLocalEvent<BiomeComponent, MapInitEvent>(OnBiomeMapInit);
        SubscribeLocalEvent<FTLStartedEvent>(OnFTLStarted);
        SubscribeLocalEvent<ShuttleFlattenEvent>(OnShuttleFlatten);
        SubscribeLocalEvent<BiomeComponent, ComponentStartup>(IndexLoadedEntities);
        SubscribeLocalEvent<BiomeComponent, ComponentRemove>(OnBiomeRemove);
        SubscribeLocalEvent<EntityTerminatingEvent>(OnEntityTerminating);
        Subs.CVar(_configManager, CVars.NetMaxUpdateRange, SetLoadRange, true);
        InitializePlayerTracker();
        InitializeConfigManager();
        InitializePlanetSetup();
        InitializeCommands();
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(ProtoReload);
    }

    private void OnFTLStarted(ref FTLStartedEvent ev)
    {
        var targetMap = _transform.ToMapCoordinates(ev.TargetCoordinates);
        var targetMapUid = _mapSystem.GetMapOrInvalid(targetMap.MapId);

        if (!TryComp<BiomeComponent>(targetMapUid, out var biome))
            return;

        var preloadArea = new Vector2(32f, 32f);
        var targetArea = new Box2(targetMap.Position - preloadArea, targetMap.Position + preloadArea);
        Preload(targetMapUid, biome, targetArea);
    }

    private static void IndexLoadedEntities(Entity<BiomeComponent> ent, ref ComponentStartup args)
    {
        var chunks = new HashSet<Vector2i>(ent.Comp.LoadedChunks);
        chunks.UnionWith(ent.Comp.LoadedEntities.Keys);
        chunks.UnionWith(ent.Comp.LoadedDecals.Keys);
        foreach (var chunk in chunks)
            ent.Comp.UnloadQueue.Enqueue(chunk);
        foreach (var (chunk, loaded) in ent.Comp.LoadedEntities)
            foreach (var uid in loaded.Keys)
                ent.Comp.EntityChunks[uid] = chunk;
    }

    private void OnEntityTerminating(ref EntityTerminatingEvent ev)
    {
        var uid = ev.Entity.Owner;
        if (_xformQuery.TryGetComponent(uid, out var xform) && xform.GridUid is { } grid &&
            _biomeQuery.TryGetComponent(grid, out var biome) &&
            biome.EntityChunks.Remove(uid, out var chunk) &&
            biome.LoadedEntities.TryGetValue(chunk, out var loaded) && loaded.Remove(uid, out var tile))
        {
            biome.InitialState.Remove(uid);
            biome.ModifiedTiles.GetOrNew(chunk).Add(tile);
        }
    }

    private void OnShuttleFlatten(ref ShuttleFlattenEvent ev)
    {
        if (!TryComp<BiomeComponent>(ev.MapUid, out var biome) ||
            !TryComp<MapGridComponent>(ev.MapUid, out var grid))
        {
            return;
        }

        var tiles = new List<(Vector2i Index, Tile Tile)>();

        foreach (var aabb in ev.AABBs)
        {
            for (var x = Math.Floor(aabb.Left); x <= Math.Ceiling(aabb.Right); x++)
            {
                for (var y = Math.Floor(aabb.Bottom); y <= Math.Ceiling(aabb.Top); y++)
                {
                    var index = new Vector2i((int)x, (int)y);
                    var chunk = SharedMapSystem.GetChunkIndices(index, ChunkSize);

                    var mod = biome.ModifiedTiles.GetOrNew(chunk * ChunkSize);

                    if (!mod.Add(index) || !TryGetBiomeTile(index, biome.Layers, biome.Seed, (ev.MapUid, grid), out var tile))
                        continue;

                    // If we flag it as modified then the tile is never set so need to do it ourselves.
                    tiles.Add((index, tile.Value));
                }
            }
        }

        _mapSystem.SetTiles(ev.MapUid, grid, tiles);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _updateTimer += frameTime;
        if (_updateTimer >= UpdateInterval)
        {
            _updateTimer = 0f;
            RefreshChunkRequests();
        }

        _generationQueue.Process();
        ProcessUnloadQueue();
    }

    private void RefreshChunkRequests()
    {
        _handledEntities.Clear();
        foreach (var active in _activeChunks.Values)
            active.Clear();

        var biomes = AllEntityQuery<BiomeComponent>();
        while (biomes.MoveNext(out var biome))
        {
            _activeChunks.GetOrNew(biome);
            _markerChunks.GetOrNew(biome);
        }
        ProcessPlayerChunkRequests();

        var grids = AllEntityQuery<BiomeComponent, MapGridComponent>();
        while (grids.MoveNext(out var uid, out var biome, out var grid))
        {
            if (biome.LifeStage != ComponentLifeStage.Running || !biome.Enabled)
                continue;

            var active = _activeChunks[biome];
            if (_unloadWork.TryGetValue(uid, out var unload) && active.ContainsKey(unload.Chunk))
            {
                unload.Steps.Dispose();
                _unloadWork.Remove(uid);
                biome.UnloadQueue.Enqueue(unload.Chunk);
            }

            foreach (var chunk in active.Keys)
                if (biome.LoadedChunks.Contains(chunk) || biome.LoadedEntities.ContainsKey(chunk))
                    biome.LastActive[chunk] = _biomeTiming.CurTime;

            QueueGeneration(biome, uid, grid);
        }
    }
}
