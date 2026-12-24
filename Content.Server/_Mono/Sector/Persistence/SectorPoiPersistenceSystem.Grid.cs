using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server._Mono.Spawning;
using Content.Server.Atmos.Components;
using Content.Server.Humanoid.Components;
using Content.Server.Spawners.Components;
using Content.Server.Spreader;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Decals;
using Content.Shared.DeviceLinking;
using Content.Shared.Fluids.Components;
using Content.Shared.Station;
using Content.Shared.Storage;
using Content.Shared.VendingMachines;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;
using Robust.Shared.Spawners;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private IDependencyCollection _dependencies = default!;

    private sealed class SkipRuntimeData<T> : ITypeWriter<T>
    {
        public DataNode Write(ISerializationManager serializationManager, T value, IDependencyCollection dependencies,
            bool alwaysWrite = false, ISerializationContext? context = null) => new MappingDataNode();
    }

    private sealed class GridLinks<T> : ITypeWriter<Dictionary<EntityUid, T>>
    {
        public DataNode Write(ISerializationManager serializationManager, Dictionary<EntityUid, T> value,
            IDependencyCollection dependencies, bool alwaysWrite = false, ISerializationContext? context = null)
        {
            var result = new MappingDataNode();
            foreach (var (uid, entry) in value)
            {
                if (serializationManager.WriteValue(uid, alwaysWrite, context) is ValueDataNode { Value: not "invalid" } id)
                    result.Add(id.Value, serializationManager.WriteValue(entry, alwaysWrite, context));
            }

            return result;
        }
    }

    private bool IsTransient(EntityUid uid) =>
        HasComp<PoiTransientComponent>(uid) || HasComp<PuddleComponent>(uid) || HasComp<TimedDespawnComponent>(uid) ||
        HasComp<ConditionalSpawnerComponent>(uid) || HasComp<EntityTableSpawnerComponent>(uid) ||
        HasComp<RandomDecalSpawnerComponent>(uid) || HasComp<RandomHumanoidSpawnerComponent>(uid) ||
        HasComp<CountSpawnerComponent>(uid) || HasComp<GridSpawnerComponent>(uid) ||
        HasComp<SpawnOnDespawnComponent>(uid) || HasComp<AtmosFixMarkerComponent>(uid);

    private static bool IsContainerFill(string type) =>
        type is "StorageFill" or "ContainerFill" or "EntityTableContainerFill" or "OpenTriggeredStorageFill" or "HandsFill";

    private record struct PrototypeState(bool Controller, bool Switchable, string[]? Fills, bool Store, MappingDataNode? Balance);

    private sealed class GridSnapshot(MappingDataNode data)
    {
        public MappingDataNode Data = data;
        public Dictionary<string, PrototypeState> Prototypes = new();

        public void IndexPrototype<T>(string id, Dictionary<string, T> components, MappingDataNode? balance = null)
        {
            var controller = components.ContainsKey("AmeController");
            var switchable = components.ContainsKey("PowerSwitchable");
            var fills = components.Keys.Where(IsContainerFill).ToArray();
            var store = components.ContainsKey("Store");
            if (controller || switchable || fills.Length != 0 || store)
                Prototypes[id] = new PrototypeState(controller, switchable, fills, store, balance);
        }
    }

    private GridSnapshot CaptureGrid(EntityUid grid)
    {
        if (!TryComp<MapGridComponent>(grid, out var mapGrid) || !_map.GetAllTiles(grid, mapGrid).MoveNext())
            throw new InvalidDataException("Refusing to overwrite a POI snapshot with an empty grid.");

        void Filter(Entity<MetaDataComponent> ent, ref bool serializable)
        {
            if (!serializable || ent.Owner == grid)
                return;

            var xform = Transform(ent);
            serializable = xform.ParentUid == grid && xform.Anchored && !EntityManager.IsQueuedForDeletion(ent) &&
                !IsTransient(ent);
        }

        var serializer = new EntitySerializer(_dependencies, new SerializationOptions
        {
            Category = FileCategory.Grid,
            MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
        });
        var provider = serializer.SerializerProvider;
        provider.RegisterSerializer(new SkipRuntimeData<SpreaderGridComponent>());
        provider.RegisterSerializer(new SkipRuntimeData<ShipRepairDataComponent>());
        provider.RegisterSerializer(new SkipRuntimeData<ContainerManagerComponent>());
        provider.RegisterSerializer(new SkipRuntimeData<DrydockComponent>());
        provider.RegisterSerializer(new GridLinks<ItemStorageLocation>());
        provider.RegisterSerializer(new GridLinks<HashSet<(ProtoId<SourcePortPrototype>, ProtoId<SinkPortPrototype>)>>());
        provider.RegisterSerializer(new SkipRuntimeData<Dictionary<string, VendingMachineInventoryEntry>>());
        provider.RegisterSerializer(new SkipRuntimeData<Dictionary<string, VendingMachineLotData>>());
        serializer.OnIsSerializeable += Filter;
        serializer.SerializeEntityRecursive(grid);
        if (serializer.GetCategory() != FileCategory.Grid)
            throw new InvalidDataException($"Failed to serialize {ToPrettyString(grid)} as a single grid.");

        var snapshot = new GridSnapshot(serializer.Write());
        foreach (var (id, components) in serializer.PrototypeCache)
        {
            MappingDataNode? balance = null;
            if (components.TryGetValue("Store", out var store))
                store.TryGet("balance", out balance);
            snapshot.IndexPrototype(id, components, balance);
        }
        return snapshot;
    }

    private static string WriteGrid(GridSnapshot snapshot, Guid? requiredBerth = null)
    {
        var berths = PrepareSnapshot(snapshot);
        if (requiredBerth is { } key && !berths.Contains(key))
            throw new InvalidDataException("Stored berth missing from grid snapshot.");
        using var writer = new StringWriter();
        var stream = new YamlStream(new YamlDocument(snapshot.Data.ToYaml()));
        stream.Save(new YamlMappingFix(new Emitter(writer)), false);
        return writer.ToString();
    }

    private HashSet<string> _spawnedKeys = new();

    public bool CanSpawn(StationConfig? station)
    {
        if (station == null || !station.gridComponents.TryGetComponent(Factory, out PersistentPoiComponent? poi) ||
            string.IsNullOrWhiteSpace(poi.PersistenceKey) || !_spawnedKeys.Contains(poi.PersistenceKey))
            return true;

        Log.Error($"Skipping duplicate POI spawn for '{poi.PersistenceKey}'.");
        return false;
    }

    public void RecordSpawn(StationConfig? station)
    {
        if (station != null && station.gridComponents.TryGetComponent(Factory, out PersistentPoiComponent? poi))
            _spawnedKeys.Add(poi.PersistenceKey);
    }

    private static bool IsEmptyLayout(MappingDataNode data)
    {
        if (!data.TryGet<SequenceDataNode>("entities", out var groups) || groups.Count != 1 ||
            groups[0] is not MappingDataNode group || !group.TryGet<SequenceDataNode>("entities", out var entries) ||
            entries.Count != 1 || entries[0] is not MappingDataNode root ||
            !root.TryGet<SequenceDataNode>("components", out var components))
            return false;

        foreach (var node in components)
        {
            if (node is MappingDataNode component && component.TryGet<ValueDataNode>("type", out var type) &&
                type.Value == "MapGrid" && component.TryGet<MappingDataNode>("chunks", out var chunks))
                return chunks.Count == 0;
        }
        return false;
    }

    public bool TryLoadGrid(MapId map, StationConfig? station, Vector2 offset, Angle rotation,
        [NotNullWhen(true)] out Entity<MapGridComponent>? grid)
    {
        grid = null;
        if (station == null || !station.gridComponents.TryGetComponent(Factory, out PersistentPoiComponent? poi) ||
            !poi.PersistGrid || GetState(poi.PersistenceKey) is not { } state ||
            string.IsNullOrWhiteSpace(state.Payload.GridYaml))
            return false;

        var key = poi.PersistenceKey;
        var layout = state.Payload.LayoutVersion;
        if (!string.IsNullOrWhiteSpace(layout) && layout != poi.LayoutVersion)
        {
            Log.Info($"Skipping grid restore for '{key}': layout {layout} != {poi.LayoutVersion}.");
            return false;
        }

        LoadResult? result = null;
        try
        {
            using var reader = new StringReader(state.Payload.GridYaml);
            if (DataNodeParser.ParseYamlStream(reader).Single().Root is not MappingDataNode data)
                throw new InvalidDataException("Missing POI grid data.");

            var emptyCandidate = IsEmptyLayout(data);
            var fallback = PrepareRestore(data, poi);
            var options = new MapLoadOptions
            {
                MergeMap = map,
                Offset = offset,
                Rotation = rotation,
                ExpectedCategory = FileCategory.Grid,
            };
            if (!_mapLoader.TryLoadGeneric(data, key, out result, options))
                throw new InvalidDataException("Could not deserialize POI grid.");

            if (result.Grids.Count != 1)
                throw new InvalidDataException("Expected a single POI grid.");

            var restored = result.Grids.Single();
            if (emptyCandidate && result.Entities.Count == 1 && Transform(restored).ChildCount == 0 &&
                !_map.GetAllTiles(restored, restored.Comp).MoveNext())
            {
                _mapLoader.Delete(result);
                state.Payload.GridYaml = null;
                Log.Warning($"POI '{key}' had no tiles or contents. Restoring its economy on the base layout.");
                return false;
            }

            if (!_map.GetAllTiles(restored, restored.Comp).MoveNext())
                throw new InvalidDataException("No tiles loaded from a nonempty or ambiguous snapshot.");
            if (fallback != null)
                ResetInvalidVariants(restored, fallback);

            grid = restored;
            _restoredGrids[key] = restored.Owner;
            Log.Info($"Restored persisted grid for POI '{key}'.");
            return true;
        }
        catch (Exception e)
        {
            _skipSave.Add(key);
            if (result != null)
                _mapLoader.Delete(result);

            Log.Error($"Grid restore failed for '{key}'. Using the base layout and preserving the save: {e}");
            return false;
        }
    }

    private void ResetInvalidVariants(Entity<MapGridComponent> grid, ITileDefinition fallback)
    {
        var replacements = new List<(Vector2i, Tile)>();
        foreach (var tileRef in _map.GetAllTiles(grid, grid.Comp))
        {
            var tile = tileRef.Tile;
            if (tile.TypeId == fallback.TileId && tile.Variant >= fallback.Variants)
                replacements.Add((tileRef.GridIndices, new Tile(tile.TypeId, tile.Flags, rotationMirroring: tile.RotationMirroring)));
        }

        _map.SetTiles(grid, replacements);
    }

    private ITileDefinition? PrepareRestore(MappingDataNode data, PersistentPoiComponent poi)
    {
        ITileDefinition? fallback = null;
        foreach (var (_, node) in data.Get<MappingDataNode>("tilemap"))
        {
            var tile = (ValueDataNode) node;
            var target = _prototypes.TryIndex<TileAliasPrototype>(tile.Value, out var alias) ? alias.Target : tile.Value;
            if (_tiles.TryGetDefinition(target, out _))
                continue;

            if (fallback == null && !_tiles.TryGetDefinition(poi.FallbackTile.Id, out fallback))
                throw new InvalidDataException($"Missing fallback tile '{poi.FallbackTile}'.");

            Log.Warning($"POI '{poi.PersistenceKey}': replacing missing tile '{tile.Value}' with '{fallback.ID}'.");
            tile.Value = fallback.ID;
        }

        var snapshot = new GridSnapshot(data);
        var excluded = new HashSet<string>();
        var groups = data.Get<SequenceDataNode>("entities");
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            var group = (MappingDataNode) groups[i];
            if (!group.TryGet<ValueDataNode>("proto", out var proto) || string.IsNullOrWhiteSpace(proto.Value))
                continue;

            var resolved = ResolveSavedEntity(proto.Value);
            if (resolved != null && !resolved.HasComp<PoiTransientComponent>(Factory))
            {
                snapshot.IndexPrototype(proto.Value, resolved.Components);
                continue;
            }

            var entities = group.Get<SequenceDataNode>("entities");
            foreach (MappingDataNode entity in entities)
                excluded.Add(entity.Get<ValueDataNode>("uid").Value);

            groups.RemoveAt(i);
            if (resolved == null)
                Log.Warning($"POI '{poi.PersistenceKey}': skipping missing prototype '{proto.Value}' (count: {entities.Count}).");
        }

        PrepareSnapshot(snapshot, excluded, _prototypes);
        return fallback;
    }

    private static HashSet<Guid> PrepareSnapshot(GridSnapshot snapshot, HashSet<string>? excluded = null, IPrototypeManager? prototypes = null)
    {
        var berths = new HashSet<Guid>();
        var data = snapshot.Data;
        var gridId = ((ValueDataNode) data.Get<SequenceDataNode>("grids").Single()).Value;
        var nullspace = data.Get<SequenceDataNode>("nullspace");
        excluded ??= new HashSet<string>();
        foreach (ValueDataNode node in nullspace)
            excluded.Add(node.Value);

        if (excluded.Contains(gridId))
            throw new InvalidDataException("Cannot remove the root POI grid.");

        nullspace.Clear();
        foreach (MappingDataNode group in data.Get<SequenceDataNode>("entities"))
        {
            var prototype = group.TryGet<ValueDataNode>("proto", out var proto)
                ? snapshot.Prototypes.GetValueOrDefault(proto.Value)
                : default;
            var entities = group.Get<SequenceDataNode>("entities");
            for (var i = entities.Count - 1; i >= 0; i--)
            {
                var entity = (MappingDataNode) entities[i];
                var id = entity.Get<ValueDataNode>("uid").Value;
                if (excluded.Contains(id))
                {
                    entities.RemoveAt(i);
                    continue;
                }

                entity.Remove("mapInit");
                entity.Remove("paused");
                entity.TryGet<SequenceDataNode>("components", out var components);
                ResetComponents(entity, components, prototype, id == gridId, excluded, prototypes, berths);
            }
        }
        return berths;
    }

    private static void ResetComponents(MappingDataNode entity, SequenceDataNode? components, PrototypeState prototype,
        bool grid, HashSet<string> excluded, IPrototypeManager? prototypes, HashSet<Guid> berths)
    {
        MappingDataNode? supplier = null;
        MappingDataNode? useDelay = null;
        MappingDataNode? store = null;
        for (var i = (components?.Count ?? 0) - 1; components != null && i >= 0; i--)
        {
            var component = (MappingDataNode) components[i];
            var type = component.Get<ValueDataNode>("type").Value;
            switch (type)
            {
                case var fill when IsContainerFill(fill):
                    components.RemoveAt(i);
                    break;
                case "Store":
                    store = component;
                    break;
                case "StoredBerth" when component.Has("berthKey"):
                    if (!component.TryGet<ValueDataNode>("berthKey", out var key) ||
                        !Guid.TryParseExact(key.Value, "D", out var berth) || berth == Guid.Empty || !berths.Add(berth))
                        throw new InvalidDataException("Invalid or duplicate stored berth key.");
                    break;
                case "Transform" when grid:
                    component.Remove("pos");
                    component.Remove("rot");
                    break;
                case "StationMember" or "PersistentPoi" or "StrategicOutpost" or "Drydock" or "StrategicMaterialStorage":
                case "ShipRepairData" or "SalvageMobRestrictionsGrid" or "Joint" or "ContainerContainer":
                case "SpreaderGrid" or "ChunkContainer" or "ActiveUserInterface" or "UserInterfaceUser":
                case "CasinoHouse" or "SpinningSlotMachine" or "ShipShielded":
                    components.RemoveAt(i);
                    break;
                case "UserInterface":
                    component.Remove("actors");
                    break;
                case "ActivatableUI":
                    component.Remove("currentSingleUser");
                    break;
                case "PowerCharge":
                    component.Remove("active");
                    break;
                case "AmeController":
                    prototype.Controller = true;
                    component.Remove("lastUpdate");
                    component.Remove("nextUpdate");
                    break;
                case "PowerSupplier":
                    supplier = component;
                    break;
                case "PowerSwitchable":
                    prototype.Switchable = true;
                    break;
                case "UseDelay":
                    useDelay = component;
                    break;
                case "Firelock":
                    component.Remove("emergencyCloseCooldown");
                    break;
                case "GasVentPump":
                    component.Remove("manualLockoutReenabledAt");
                    component.Remove("isPressureLockoutManuallyDisabled");
                    break;
                case "DisposalUnit":
                    component.Remove("lastExitAttempt");
                    break;
                case "BatterySelfRecharger":
                    component.Remove("nextAutoRecharge");
                    break;
                case "PoweredLight":
                    component.Remove("lastThunk");
                    component.Remove("lastGhostBlink");
                    break;
                case "Holopad":
                    component.Remove("controlLockoutEndTime");
                    component.Remove("controlLockoutCoolDownEndTime");
                    break;
                case "Docking":
                    component.Remove("dockedWith");
                    component.Remove("dockJointId");
                    break;
                case "Storage":
                    component.Remove("storedItems");
                    break;
                case "ResearchServer":
                    component.Remove("points");
                    break;
                case "TechnologyDatabase":
                    component.Remove("unlockedTechnologies");
                    component.Remove("unlockedRecipes");
                    break;
                case "MaterialStorage":
                    component.Remove("storage");
                    break;
                case "DeviceNetwork" or "DeviceList":
                    component.Remove("configurators");
                    if (component.TryGet<SequenceDataNode>(type == "DeviceNetwork" ? "deviceLists" : "devices", out var devices))
                    {
                        for (var j = devices.Count - 1; j >= 0; j--)
                        {
                            var device = devices.Cast<ValueDataNode>(j).Value;
                            if (device == "invalid" || excluded.Contains(device))
                                devices.RemoveAt(j);
                        }
                    }
                    break;
                case "DeviceLinkSource":
                    if (component.TryGet<MappingDataNode>("linkedPorts", out var ports))
                    {
                        ports.Remove("invalid");
                        foreach (var id in excluded)
                            ports.Remove(id);
                    }
                    break;
                case "Company" when prototypes != null:
                    if (component.TryGet<ValueDataNode>("companyName", out var company) && !prototypes.HasIndex<CompanyPrototype>(company.Value))
                        company.Value = "None";
                    break;
                case "CompanyAccessReader" when prototypes != null:
                    if (component.TryGet<SequenceDataNode>("requiredCompanies", out var companies))
                    {
                        for (var j = companies.Count - 1; j >= 0; j--)
                        {
                            if (!prototypes.HasIndex<CompanyPrototype>(companies.Cast<ValueDataNode>(j).Value))
                                companies.RemoveAt(j);
                        }
                    }
                    break;
                case "DecalGrid" when prototypes != null:
                    if (component.TryGet<MappingDataNode>("chunkCollection", out var chunks) &&
                        chunks.TryGet<SequenceDataNode>("nodes", out var decals))
                    {
                        for (var j = decals.Count - 1; j >= 0; j--)
                        {
                            var decal = decals.Cast<MappingDataNode>(j).Get<MappingDataNode>("node");
                            if (!prototypes.HasIndex<DecalPrototype>(decal.Get<ValueDataNode>("id").Value))
                                decals.RemoveAt(j);
                        }
                    }
                    break;
                case "BallisticAmmoProvider":
                    component.Remove("entities");
                    break;
                case "Actions":
                    component.Remove("actions");
                    break;
                case "ActionGrant":
                    component.Remove("actionEntities");
                    break;
                case "CombatMode":
                    component.Remove("combatToggleActionEntity");
                    break;
            }
        }

        entity.TryGet<SequenceDataNode>("missingComponents", out var missing);
        if (prototype.Fills is { Length: > 0 } fills)
        {
            if (missing == null)
            {
                missing = new SequenceDataNode();
                entity.Add("missingComponents", missing);
            }

            foreach (var fill in fills)
            {
                if (!IsMissing(missing, fill))
                    missing.Add(new ValueDataNode(fill));
            }
        }

        if (store == null && prototype.Store && !IsMissing(missing, "Store"))
        {
            if (components == null)
            {
                components = new SequenceDataNode();
                entity.Add("components", components);
            }

            store = new MappingDataNode { { "type", "Store" } };
            components.Add(store);
        }

        if (store != null && !store.Has("balance"))
            store.Add("balance", prototype.Balance?.Copy() ?? new MappingDataNode());

        if (prototype.Controller && !IsMissing(missing, "AmeController"))
            supplier?.Remove("supplyRate");

        if (prototype.Switchable && !IsMissing(missing, "PowerSwitchable") &&
            useDelay != null && useDelay.TryGet<MappingDataNode>("delays", out var delays))
        {
            foreach (var (_, entry) in delays)
            {
                if (entry is not MappingDataNode delay)
                    continue;

                delay.Remove("startTime");
                delay.Remove("endTime");
            }
        }
    }

    private static bool IsMissing(SequenceDataNode? missing, string type)
    {
        if (missing == null)
            return false;

        foreach (ValueDataNode name in missing)
        {
            if (name.Value == type)
                return true;
        }

        return false;
    }
}
