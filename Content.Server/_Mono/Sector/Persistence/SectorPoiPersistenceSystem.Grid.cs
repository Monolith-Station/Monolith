using System.IO;
using System.Linq;
using Content.Server._Mono.Spawning;
using Content.Server.Atmos.Components;
using Content.Server.Humanoid.Components;
using Content.Server.Spawners.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Materials;
using Content.Shared.Research.Components;
using Content.Shared.Research.Systems;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private SharedResearchSystem _research = default!;
    [Dependency] private SharedMaterialStorageSystem _matStorage = default!;

    [Dependency] private IPrototypeManager _prototypes = default!;

    private bool _readingSnapshot;
    private HashSet<string>? _oneShotPrototypes;

    private static bool IsOneShot(IComponent component) => component is
        ConditionalSpawnerComponent or EntityTableSpawnerComponent or RandomDecalSpawnerComponent or
        RandomHumanoidSpawnerComponent or CountSpawnerComponent or GridSpawnerComponent or
        SpawnOnDespawnComponent or AtmosFixMarkerComponent;

    private void OnBeforeEntityRead(BeforeEntityReadEvent args)
    {
        if (!_readingSnapshot)
            return;

        _readingSnapshot = false;
        _oneShotPrototypes ??= _prototypes.EnumeratePrototypes<EntityPrototype>()
            .Where(proto => proto.Components.Values.Any(entry => IsOneShot(entry.Component)))
            .Select(proto => proto.ID)
            .ToHashSet();
        args.DeletedPrototypes.UnionWith(_oneShotPrototypes);
    }

    private string? TrySerializeGrid(EntityUid gridUid, PersistentPoiComponent poi)
    {
        if (!HasComp<MapGridComponent>(gridUid))
            return null;

        try
        {
            var excluded = PrepareGridForSave(gridUid);
            void Filter(Entity<MetaDataComponent> ent, ref bool serializable)
            {
                if (excluded.Contains(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner))
                    serializable = false;
            }

            using var writer = new StringWriter();
            _mapLoader.OnIsSerializable += Filter;
            try
            {
                if (_mapLoader.TrySaveGrid(gridUid, writer))
                    return writer.ToString();

                Log.Error($"Failed to serialize grid for POI '{poi.PersistenceKey}'.");
                return null;
            }
            finally
            {
                _mapLoader.OnIsSerializable -= Filter;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Grid serialize failed for POI '{poi.PersistenceKey}': {e}");
            return null;
        }
    }

    private HashSet<EntityUid> PrepareGridForSave(EntityUid gridUid)
    {
        var excluded = new HashSet<EntityUid>();
        var query = AllEntityQuery<TransformComponent>();
        while (query.MoveNext(out var uid, out var xform))
        {
            if (xform.GridUid != gridUid || uid == gridUid)
                continue;

            if (!xform.Anchored || EntityManager.IsQueuedForDeletion(uid) || AllComps(uid).Any(IsOneShot))
            {
                excluded.Add(uid);
                continue;
            }

            StripContents(uid);
            ClearDocking(uid);
            ResetFromPrototype(uid);
        }

        return excluded;
    }

    private void StripContents(EntityUid uid)
    {
        if (TryComp(uid, out ContainerManagerComponent? manager))
        {
            foreach (var container in _containers.GetAllContainers(uid, manager))
            {
                var removed = _containers.EmptyContainer(container, force: true, reparent: false);
                foreach (var ent in removed)
                {
                    if (Exists(ent))
                        QueueDel(ent);
                }
            }
        }

        if (!TryComp(uid, out ItemSlotsComponent? slots))
            return;

        foreach (var slot in slots.Slots.Values)
        {
            if (slot.Item is not { } item)
                continue;

            if (_containers.TryGetContainingContainer((item, null, null), out var containing))
                _containers.Remove(item, containing, force: true, reparent: false);

            if (Exists(item))
                QueueDel(item);
        }
    }

    private void ClearDocking(EntityUid uid)
    {
        if (!TryComp(uid, out DockingComponent? dock))
            return;

        if (dock.DockedWith != null)
            _docking.Undock((uid, dock));
    }

    private void ResetFromPrototype(EntityUid uid)
    {
        if (TryComp(uid, out ResearchServerComponent? server))
        {
            server.Points = 0;
            Dirty(uid, server);
        }

        ResetProgress(uid);
    }

    private void ResetProgress(EntityUid uid)
    {
        if (HasComp<TechnologyDatabaseComponent>(uid))
            _research.ClearTechs(uid);

        if (TryComp(uid, out MaterialStorageComponent? storage))
        {
            foreach (var (mat, _) in _matStorage.GetStoredMaterials((uid, storage)))
            {
                _matStorage.TrySetMaterialAmount(uid, mat, 0, storage);
            }
        }
    }

    private void TryApplyGridYaml(EntityUid oldGrid, PersistentPoiComponent poi, string yaml, string? savedLayout)
    {
        if (!string.IsNullOrWhiteSpace(savedLayout) &&
            !string.Equals(savedLayout, poi.LayoutVersion, StringComparison.Ordinal))
        {
            Log.Info($"Skipping grid restore for '{poi.PersistenceKey}': layout {savedLayout} != {poi.LayoutVersion}.");
            return;
        }

        if (!TryComp(oldGrid, out TransformComponent? oldXform) || oldXform.MapUid == null)
            return;

        var mapId = oldXform.MapID;
        var worldPos = _xform.GetWorldPosition(oldGrid);
        var worldRot = _xform.GetWorldRotation(oldGrid);

        try
        {
            using var reader = new StringReader(yaml);
            _readingSnapshot = true;
            if (!_mapLoader.TryLoadGrid(mapId, reader, poi.PersistenceKey, out var loaded))
            {
                Log.Error($"Failed to load persisted grid for '{poi.PersistenceKey}'.");
                return;
            }

            var newGrid = loaded.Value.Owner;
            _xform.SetWorldPosition(newGrid, worldPos);
            _xform.SetWorldRotation(newGrid, worldRot);

            QueueDel(oldGrid);
            Log.Info($"Restored persisted grid for POI '{poi.PersistenceKey}'.");
        }
        catch (Exception e)
        {
            Log.Error($"Grid restore failed for '{poi.PersistenceKey}': {e}");
        }
        finally
        {
            _readingSnapshot = false;
        }
    }
}
