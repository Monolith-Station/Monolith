using System.Numerics;
using Content.Server.Cargo.Systems;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.StationEvents.Components;
using Content.Shared.GameTicking.Components;
using Robust.Shared.Random;
using Content.Server._NF.Salvage;
using Content.Server._NF.Bank;
using Content.Shared._NF.Bank.BUI;
using Content.Server.GameTicking;
using Content.Server.Procedural;
using Robust.Shared.Prototypes;
using Content.Shared.Salvage;
using Content.Server.Maps.NameGenerators;
using Content.Server.StationEvents.Events;
using Content.Server._NF.Station.Systems;
using Content.Server._NF.StationEvents.Components;
using Robust.Shared.EntitySerialization.Systems;
using Content.Server._Mono.StationEvents;
using Content.Server._Mono.Salvage;
using Content.Server._Mono.GridClaimer;
using Content.Server._Mono.Store.Components;
using Content.Server._Mono.Store;
using Newtonsoft.Json;

namespace Content.Server._NF.StationEvents.Events;

public sealed partial class BluespaceErrorRule : StationEventSystem<BluespaceErrorRuleComponent>
{
    NanotrasenNameGenerator _nameGenerator = new();
    [Dependency] private MapSystem _map = default!;
    [Dependency] private IPrototypeManager _protoManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private DungeonSystem _dungeon = default!;
    [Dependency] private ShipwreckSystem _wrecks = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private PricingSystem _pricing = default!;
    [Dependency] private LinkedLifecycleGridSystem _linkedLifecycleGrid = default!;
    [Dependency] private StationRenameWarpsSystems _renameWarps = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private SharedSalvageSystem _salvage = default!;
    [Dependency] private AutoExtendRuleSystem _autoExtend = default!;
    [Dependency] private CurrencyInjectionSystem _currencyInjection = default!;

    public override void Initialize()
    {
        base.Initialize();
    }

    protected override void Started(EntityUid uid, BluespaceErrorRuleComponent component, GameRuleComponent gameRule, GameRuleStartedEvent args)
    {
        base.Started(uid, component, gameRule, args);

        if (!_map.TryGetMap(GameTicker.DefaultMap, out var mapUid))
            return;

        var spawnCoords = new EntityCoordinates(mapUid.Value, Vector2.Zero);

        // Spawn on a dummy map and try to FTL if possible, otherwise dump it.
        _map.CreateMap(out var mapId);

        foreach (var group in component.Groups.Values)
        {
            var count = _random.Next(group.MinCount, group.MaxCount + 1);
            if (group is BluespaceGridSpawnGroup { Shipwreck: { } id } salvage)
            {
                var wreck = _protoManager.Index(id);
                var vessels = _wrecks.GetCandidates(wreck);
                foreach (var pos in _wrecks.GetWreckPositions(group.MinimumDistance, group.MaximumDistance, count))
                {
                    component.PendingWrecks ??= new();
                    component.PendingWrecks.Enqueue(new(salvage, wreck, vessels, spawnCoords.WithPosition(pos)));
                }
                continue;
            }

            for (var i = 0; i < count; i++)
            {
                EntityUid spawned;

                if (group.MinimumDistance > 0f)
                {
                    spawnCoords = spawnCoords.WithPosition(_random.NextVector2(group.MinimumDistance, group.MaximumDistance));
                }

                switch (group)
                {
                    case BluespaceDungeonSpawnGroup dungeon:
                        if (!TryDungeonSpawn(spawnCoords, component, ref dungeon, i, out spawned))
                            continue;

                        break;
                    case BluespaceGridSpawnGroup grid:
                        if (!TryGridSpawn(spawnCoords, uid, mapId, ref grid, i, out spawned))
                            continue;

                        break;
                    default:
                        throw new NotImplementedException();
                }

                RegisterGrid(uid, component, group, spawned);
            }
        }

        _map.DeleteMap(mapId);
        SpawnNextWreck(uid, component);
    }

    protected override void ActiveTick(EntityUid uid, BluespaceErrorRuleComponent component, GameRuleComponent gameRule, float frameTime)
    {
        if (component.PendingWrecks != null && Timing.CurTime >= component.NextWreck)
            SpawnNextWreck(uid, component);
    }

    private void SpawnNextWreck(EntityUid uid, BluespaceErrorRuleComponent component)
    {
        if (component.PendingWrecks is not { } queue || !queue.TryDequeue(out var next))
            return;

        if (queue.Count == 0)
            component.PendingWrecks = null;
        else
            component.NextWreck = Timing.CurTime + component.WreckInterval;

        if (next.Target.IsValid(EntityManager) && _wrecks.TrySpawn(next.Config, next.Candidates, next.Target, out var spawned))
            RegisterGrid(uid, component, next.Group, spawned);
    }

    private void RegisterGrid(EntityUid uid, BluespaceErrorRuleComponent component, IBluespaceSpawnGroup group, EntityUid spawned)
    {
        if (group.NameLoc is { Count: > 0 })
        {
            _metadata.SetEntityName(spawned, Loc.GetString(_random.Pick(group.NameLoc)));
        }
        else if (_protoManager.TryIndex(group.NameDataset, out var dataset))
        {
            string gridName;
            switch (group.NameDatasetType)
            {
                case BluespaceDatasetNameType.FTL:
                    gridName = _salvage.GetFTLName(dataset, _random.Next());
                    break;
                case BluespaceDatasetNameType.Nanotrasen:
                    gridName = _nameGenerator.FormatName(Loc.GetString(_random.Pick(dataset.Values)) + " {1}"); // We need the prefix.
                    break;
                case BluespaceDatasetNameType.Verbatim:
                default:
                    gridName = Loc.GetString(_random.Pick(dataset.Values));
                    break;
            }

            _metadata.SetEntityName(spawned, gridName);
        }

        if (group.NameWarp)
        {
            bool? adminOnly = group.HideWarp ? true : null;
            _renameWarps.SyncWarpPointsToGrid(spawned, forceAdminOnly: adminOnly);
        }

        EntityManager.AddComponents(spawned, group.AddComponents);

        component.GridsUid.Add(spawned);
        component.StartingValue += component.RewardAccounts.Count > 0
            ? _pricing.AppraiseGrid(spawned)
            : 0;

        if (component.ExtendIfPopulated)
            _autoExtend.AutoExtend(uid, spawned);
    }

    private bool TryDungeonSpawn(EntityCoordinates spawnCoords, BluespaceErrorRuleComponent component, ref BluespaceDungeonSpawnGroup group, int i, out EntityUid spawned)
    {
        spawned = EntityUid.Invalid;

        // handle empty prototype list, _random.Pick throws
        if (group.Protos.Count <= 0)
            return false;

        // Enforce randomness with some round-robin-ish behaviour
        int maxIndex = group.Protos.Count - (i % group.Protos.Count);
        int index = _random.Next(maxIndex);
        var dungeonProtoId = group.Protos[index];
        // Move selected item to the end of the list
        group.Protos.RemoveAt(index);
        group.Protos.Add(dungeonProtoId);

        if (!_protoManager.TryIndex(dungeonProtoId, out var dungeonProto))
        {
            return false;
        }

        _map.CreateMap(out var mapId);

        var spawnedGrid = _map.CreateGridEntity(mapId);

        _transform.SetMapCoordinates(spawnedGrid, new MapCoordinates(Vector2.Zero, mapId));
        _dungeon.GenerateDungeon(dungeonProto, dungeonProto.ID, spawnedGrid.Owner, spawnedGrid.Comp, Vector2i.Zero, _random.Next(), spawnCoords); // Frontier: add dungeonProto.ID

        spawned = spawnedGrid.Owner;
        component.MapsUid.Add(mapId);
        return true;
    }

    private bool TryGridSpawn(EntityCoordinates spawnCoords, EntityUid stationUid, MapId mapId, ref BluespaceGridSpawnGroup group, int i, out EntityUid spawned)
    {
        spawned = EntityUid.Invalid;

        if (group.Paths.Count == 0)
        {
            Log.Error($"Found no paths for GridSpawn");
            return false;
        }

        // Enforce randomness with some round-robin-ish behaviour
        int maxIndex = group.Paths.Count - (i % group.Paths.Count);
        int index = _random.Next(maxIndex);
        var path = group.Paths[index];
        // Move selected item to the end of the list
        group.Paths.RemoveAt(index);
        group.Paths.Add(path);

        // Do we support maps with multiple grids?
        if (_loader.TryLoadGrid(mapId, path, out var ent))
        {
            if (HasComp<ShuttleComponent>(ent.Value))
            {
                _shuttle.TryFTLProximity(ent.Value.Owner, spawnCoords);
            }

            if (group.NameGrid)
            {
                var name = path.FilenameWithoutExtension;
                _metadata.SetEntityName(ent.Value, name);
            }

            spawned = ent.Value;
            return true;
        }

        Log.Error($"Error loading gridspawn for {ToPrettyString(stationUid)} / {path}");
        return false;
    }

    protected override void Ended(EntityUid uid, BluespaceErrorRuleComponent component, GameRuleComponent gameRule, GameRuleEndedEvent args)
    {
        base.Ended(uid, component, gameRule, args);
        component.PendingWrecks = null;

        foreach (var componentGridUid in component.GridsUid)
        {
            _wrecks.EndGridSurvey(componentGridUid);
            if (!TryComp<TransformComponent>(componentGridUid, out var gridTransform) ||
                gridTransform.GridUid is not { } gridUid)
                continue;

            // don't delete it if claimed
            if (TryComp<ClaimableGridComponent>(gridUid, out var claimable) && claimable.Claimed)
                continue;

            if (component.DeleteGridsOnEnd)
            {
                // Handle mobrestrictions getting deleted
                var query = AllEntityQuery<NFSalvageMobRestrictionsComponent>();

                while (query.MoveNext(out var salvUid, out var salvMob))
                {
                    if (!salvMob.DespawnIfOffLinkedGrid)
                    {
                        var transform = Transform(salvUid);
                        if (transform.GridUid != salvMob.LinkedGridEntity)
                        {
                            RemComp<NFSalvageMobRestrictionsComponent>(salvUid);
                            continue;
                        }
                    }

                    if (gridTransform.GridUid == salvMob.LinkedGridEntity)
                    {
                        QueueDel(salvUid);
                    }
                }

                var playerMobs = _linkedLifecycleGrid.GetEntitiesToReparent(gridUid);
                foreach (var mob in playerMobs)
                {
                    _transform.DetachEntity(mob.Entity.Owner, mob.Entity.Comp);
                }

                // Skip appraisal if there's no reward account. Appraisal eats up too much
                // frame time for very large grids (e.g. vgroids).
                var gridValue = component.RewardAccounts.Count > 0
                    ? _pricing.AppraiseGrid(gridUid, null)
                    : 0;

                // Mono: currency injections
                if (TryComp<CurrencyInjectionOnBluespaceErrorComponent>(uid, out var comp))
                {
                    var childQuery = Transform(gridUid).ChildEnumerator;
                    var requiredEntitiesFound = true;
                    foreach (var entProtoId in comp.RequiredEntities)
                    {
                        requiredEntitiesFound = false;
                        while (childQuery.MoveNext(out var entity))
                        {
                            var metaData = MetaData(entity);
                            if (metaData.EntityPrototype != null && entProtoId.Equals(metaData.EntityPrototype.ID))
                            {
                                requiredEntitiesFound = true;
                                break;
                            }
                        }
                        if (!requiredEntitiesFound)
                            break;
                    }
                    if (gridValue / component.StartingValue > comp.IntegrityRequirement && requiredEntitiesFound) // good job!
                        _currencyInjection.InjectCurrency(comp.Injection);
                }
                // Mono end

                // Deletion has to happen before grid traversal re-parents players.
                Del(gridUid);

                foreach (var mob in playerMobs)
                {
                    _transform.SetCoordinates(mob.Entity.Owner, new EntityCoordinates(mob.MapUid, mob.MapPosition));
                }

                foreach (var (account, rewardCoeff) in component.RewardAccounts)
                {
                    var reward = (int)(gridValue * rewardCoeff);
                    _bank.TrySectorDeposit(account, reward, LedgerEntryType.BluespaceReward);
                }
            }
        }

        foreach (MapId mapId in component.MapsUid)
        {
            if (_map.MapExists(mapId))
                _map.DeleteMap(mapId);
        }
    }
}
