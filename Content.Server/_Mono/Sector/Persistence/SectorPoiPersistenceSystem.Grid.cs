using System.IO;
using System.Text;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Materials;
using Content.Shared.Research.Components;
using Content.Shared.Research.Systems;
using Robust.Shared.Containers;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private SharedResearchSystem _research = default!;
    [Dependency] private SharedMaterialStorageSystem _matStorage = default!;

    private string? TrySerializeGrid(EntityUid gridUid, PersistentPoiComponent poi)
    {
        if (!HasComp<MapGridComponent>(gridUid))
            return null;

        try
        {
            PrepareGridForSave(gridUid);

            var path = new ResPath($"/sector_poi_tmp/{poi.PersistenceKey}.yml");
            var user = IoCManager.Resolve<IResourceManager>().UserData;
            user.CreateDir(path.Directory);

            if (!_mapLoader.TrySaveGrid(gridUid, path))
            {
                Log.Error($"Failed to serialize grid for POI '{poi.PersistenceKey}'.");
                return null;
            }

            if (!user.Exists(path))
                return null;

            using var stream = user.OpenRead(path);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var yaml = reader.ReadToEnd();
            user.Delete(path);
            return string.IsNullOrWhiteSpace(yaml) ? null : yaml;
        }
        catch (Exception e)
        {
            Log.Error($"Grid serialize failed for POI '{poi.PersistenceKey}': {e}");
            return null;
        }
    }

    private void PrepareGridForSave(EntityUid gridUid)
    {
        var toDelete = new List<EntityUid>();
        var query = EntityQueryEnumerator<TransformComponent>();
        while (query.MoveNext(out var uid, out var xform))
        {
            if (xform.GridUid != gridUid || uid == gridUid)
                continue;

            if (!xform.Anchored)
            {
                toDelete.Add(uid);
                continue;
            }

            StripContents(uid);
            ClearDocking(uid);
            ResetFromPrototype(uid);
        }

        foreach (var uid in toDelete)
        {
            if (Exists(uid))
                QueueDel(uid);
        }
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
            var path = new ResPath($"/sector_poi_tmp/{poi.PersistenceKey}_load.yml");
            var user = IoCManager.Resolve<IResourceManager>().UserData;
            user.CreateDir(path.Directory);
            user.WriteAllText(path, yaml);

            if (!_mapLoader.TryLoadGrid(mapId, path, out var loaded))
            {
                Log.Error($"Failed to load persisted grid for '{poi.PersistenceKey}'.");
                if (user.Exists(path))
                    user.Delete(path);
                return;
            }

            if (user.Exists(path))
                user.Delete(path);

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
    }
}
