using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Construction.Completions;
using Content.Server.Construction.Components;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.NodeGroups;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Spreader;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Construction;
using Content.Shared.Construction.Prototypes;
using Content.Shared.Construction.Steps;
using Content.Shared.Decals;
using Content.Shared.DeviceLinking;
using Content.Shared.DoAfter;
using Content.Shared.Instruments;
using Content.Shared.Lathe;
using Content.Shared.NodeContainer;
using Content.Shared.SmartFridge;
using Content.Shared.Station;
using Content.Shared.StationRecords;
using Content.Shared.Storage;
using Content.Shared.Telephone;
using Content.Shared.VendingMachines;
using Content.Shared.Whitelist;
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
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private IDependencyCollection _dependencies = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    private static ProtoId<PoiPersistenceRulesPrototype> DefaultRules = "Default";

    private sealed class SkipRuntimeData<T> : ITypeWriter<T>
    {
        public DataNode Write(ISerializationManager serializationManager, T value, IDependencyCollection dependencies,
            bool alwaysWrite = false, ISerializationContext? context = null) => new MappingDataNode();
    }

    private sealed class PartSlots(IPrototypeManager prototypes)
    {
        private Dictionary<ProtoId<ConstructionGraphPrototype>, HashSet<string>> _slots = new();

        public HashSet<string> For(ConstructionComponent construction)
        {
            if (_slots.TryGetValue(construction.Graph, out var slots))
                return slots;

            _slots[construction.Graph] = slots = new();
            if (!prototypes.TryIndex(construction.Graph, out var graph))
                return slots;

            void AddContainers(IReadOnlyList<IGraphAction> actions)
            {
                foreach (var action in actions)
                {
                    if (action is AddContainer { Container: { Length: > 0 } id })
                        slots.Add(id);
                }
            }

            foreach (var node in graph.Nodes.Values)
            {
                AddContainers(node.Actions);
                foreach (var edge in node.Edges)
                {
                    AddContainers(edge.Completed);
                    foreach (var step in edge.Steps)
                    {
                        AddContainers(step.Completed);
                        if (step is EntityInsertConstructionGraphStep { Store.Length: > 0 } insert)
                            slots.Add(insert.Store);
                    }
                }
            }
            return slots;
        }
    }

    internal sealed class GridLinks<T> : ITypeWriter<Dictionary<EntityUid, T>>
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

    private PoiPersistenceRulesPrototype Rules => _prototypes.Index(DefaultRules);

    private bool IsTransient(EntityUid uid) => _whitelist.IsValid(Rules.Exclude, uid);

    private record struct PrototypeState(bool Controller, string[]? Fills, bool Store,
        MappingDataNode? Balance, HashSet<string>? Resets, MappingDataNode? EmptySolutions, MappingDataNode? SlotFills);

    private sealed class GridSnapshot(MappingDataNode data, PoiPersistenceRulesPrototype rules)
    {
        public MappingDataNode Data = data;
        public PoiPersistenceRulesPrototype Rules = rules;
        public Dictionary<string, PrototypeState> Prototypes = new();

        public void IndexPrototype<T>(string id, Dictionary<string, T> components, MappingDataNode? balance = null,
            MappingDataNode? emptySolutions = null, MappingDataNode? slotFills = null)
        {
            var controller = components.ContainsKey("AmeController");
            var fills = components.Keys.Where(Rules.SuppressFills.Contains).ToArray();
            var store = components.ContainsKey("Store");
            HashSet<string>? resets = null;
            foreach (var (marker, types) in Rules.ResetByComponent)
            {
                if (components.ContainsKey(marker))
                    (resets ??= new()).UnionWith(types);
            }
            if (controller || fills.Length != 0 || store || resets != null)
                Prototypes[id] = new PrototypeState(controller, fills, store, balance, resets, emptySolutions, slotFills);
        }
    }

    private GridSnapshot CaptureGrid(string key, EntityUid grid, SectorPoiPayload payload)
    {
        if (!TryComp<MapGridComponent>(grid, out var mapGrid) || !_map.GetAllTiles(grid, mapGrid).MoveNext())
            throw new InvalidDataException("Refusing to overwrite a POI snapshot with an empty grid.");

        var rules = Rules;
        bool AllowUnanchored(EntityUid uid)
        {
            foreach (var list in rules.AllowUnanchored)
            {
                if (_whitelist.IsValid(list, uid))
                    return true;
            }
            return false;
        }

        var managers = GetEntityQuery<ContainerManagerComponent>();
        var construction = GetEntityQuery<ConstructionComponent>();
        var machines = GetEntityQuery<MachineComponent>();
        var reactors = GetEntityQuery<NuclearReactorComponent>();
        var partSlots = new PartSlots(_prototypes);
        var installed = new HashSet<EntityUid>();
        var containers = new Dictionary<EntityUid, Dictionary<string, BaseContainer>>();

        void Filter(Entity<MetaDataComponent> ent, ref bool serializable)
        {
            if (!serializable || ent.Owner == grid)
                return;

            var xform = Transform(ent);
            var included = xform.ParentUid == grid ? xform.Anchored || AllowUnanchored(ent) : installed.Contains(ent);
            serializable = included && !EntityManager.IsQueuedForDeletion(ent) && !_whitelist.IsValid(rules.Exclude, ent);
            if (!serializable || !managers.TryComp(ent, out var manager))
                return;

            var slots = construction.TryComp(ent, out var building) ? partSlots.For(building) : null;
            var machine = machines.CompOrNull(ent);
            var reactor = reactors.HasComp(ent);
            if (slots is not { Count: > 0 } && machine == null && !reactor)
                return;

            Dictionary<string, BaseContainer>? saved = null;
            foreach (var (id, container) in manager.Containers)
            {
                if (slots?.Contains(id) != true && container != machine?.BoardContainer && container != machine?.PartContainer &&
                    !(reactor && id == Drydock.DrydockSystem.EngineeringStage))
                    continue;

                saved ??= ent.Comp.EntityPrototype is { } proto && proto.TryComp<ContainerManagerComponent>(out var defaults, Factory)
                    ? new(defaults.Containers)
                    : new();
                saved[id] = container;
                installed.UnionWith(container.ContainedEntities);
            }

            if (saved != null)
                containers.Add(ent, saved);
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
        provider.RegisterSerializer(new SkipRuntimeData<ActiveInstrumentComponent>());
        provider.RegisterSerializer(new GridLinks<ItemStorageLocation>());
        provider.RegisterSerializer(new GridLinks<HashSet<(ProtoId<SourcePortPrototype>, ProtoId<SinkPortPrototype>)>>());
        provider.RegisterSerializer(new SkipRuntimeData<Dictionary<string, VendingMachineInventoryEntry>>());
        provider.RegisterSerializer(new SkipRuntimeData<Dictionary<string, VendingMachineLotData>>());
        provider.RegisterSerializer(new SkipRuntimeData<Dictionary<SmartFridgeEntry, HashSet<NetEntity>>>());
        provider.RegisterSerializer(new SkipRuntimeData<List<LatheRecipeBatch>>());
        provider.RegisterSerializer(new SkipRuntimeData<DoAfterId>());
        provider.RegisterSerializer(new SkipRuntimeData<StationRecordsFilter>());
        provider.RegisterSerializer(new SkipRuntimeData<TelephoneCallRecord>());
        serializer.OnIsSerializeable += Filter;
        serializer.SerializeEntityRecursive(grid);
        if (serializer.GetCategory() != FileCategory.Grid)
            throw new InvalidDataException($"Failed to serialize {ToPrettyString(grid)} as a single grid.");

        var nodes = GetEntityQuery<NodeContainerComponent>();
        foreach (var (uid, entity) in serializer.EntityData.Values)
        {
            if (reactors.TryComp(uid, out var reactor) && !reactor.ApplyPrefab &&
                Transform(uid) is { Anchored: true } transform && transform.ParentUid == grid)
            {
                var tile = _map.LocalToTile(grid, mapGrid, transform.Coordinates);
                if (_loadingDock.CapturePoiReactor(uid, tile) is { } state)
                    (payload.ReactorsV1 ??= []).Add(state);
                else
                    Log.Warning($"POI '{key}': saving reactor at {tile} with prototype internals.");
            }

            if (nodes.TryComp(uid, out var container))
                CapturePipeGas(entity, container);

            if (containers.TryGetValue(uid, out var saved))
                GetOrAddComponent(entity, "ContainerContainer")["containers"] =
                    _serialization.WriteValue(saved, context: serializer, notNullableOverride: true);
        }

        var snapshot = new GridSnapshot(serializer.Write(), rules);
        foreach (var (id, components) in serializer.PrototypeCache)
        {
            MappingDataNode? balance = null;
            if (components.TryGetValue("Store", out var store))
                store.TryGet("balance", out balance);
            snapshot.IndexPrototype(id, components, balance);
        }
        return snapshot;
    }

    private void CapturePipeGas(MappingDataNode entity, NodeContainerComponent container)
    {
        MappingDataNode? contents = null;
        foreach (var (name, node) in container.Nodes)
        {
            if (node is not PipeNode { NodeGroup: IPipeNet net } pipe || pipe.Volume <= 0 ||
                net.Air.Volume <= 0 || net.Air.Immutable || net.Air.TotalMoles <= 0)
                continue;

            var gas = net.Air.Clone();
            gas.Multiply(Math.Min(1f, pipe.Volume / gas.Volume));
            gas.Volume = pipe.Volume;
            contents ??= new MappingDataNode();
            contents.Add(name, _serialization.WriteValue(gas, notNullableOverride: true));
        }

        if (contents != null)
            GetOrAddComponent(entity, "PoiPipeGas")["contents"] = contents;
    }

    private void RestorePipeGas(Entity<PoiPipeGasComponent> ent, ref NodeGroupsRebuilt args)
    {
        if (TryComp<NodeContainerComponent>(ent, out var container))
        {
            foreach (var (name, gas) in ent.Comp.Contents)
            {
                if (!container.Nodes.TryGetValue(name, out var node) || node is not PipeNode { NodeGroup: IPipeNet net })
                    continue;

                if (net.Air.TotalMoles == 0)
                    net.Air.Temperature = gas.Temperature;
                _atmos.Merge(net.Air, gas);
            }
        }

        ent.Comp.Contents.Clear();
        RemCompDeferred<PoiPipeGasComponent>(ent);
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
            if (state.Payload.GridYaml.Contains(LegacyBoard, StringComparison.Ordinal))
                MigrateInlineBoards(data);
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
                _gridFallbacks.TryAdd(key, false);
                Log.Warning($"POI '{key}' had no tiles or contents. Using the base layout and preserving the saved snapshot.");
                return false;
            }

            if (!_map.GetAllTiles(restored, restored.Comp).MoveNext())
                throw new InvalidDataException("No tiles loaded from a nonempty or ambiguous snapshot.");
            if (fallback != null)
                ResetInvalidVariants(restored, fallback);

            if (state.Payload.ReactorsV1 is { } reactors)
            {
                foreach (var reactor in reactors)
                {
                    if (reactor == null)
                    {
                        Log.Warning($"POI '{key}': skipped a missing reactor record.");
                        continue;
                    }

                    var tile = new Vector2i(reactor.Key.X, reactor.Key.Y);
                    var matches = _map.GetAnchoredEntities(restored, tile)
                        .Where(ent => HasComp<NuclearReactorComponent>(ent) && MetaData(ent).EntityPrototype?.ID == reactor.Key.Host)
                        .Take(2).ToArray();
                    if (matches.Length != 1 || !_loadingDock.RestorePoiReactor(matches[0], reactor))
                        Log.Warning($"POI '{key}': couldn't restore reactor internals at {tile}, keeping defaults.");
                }
            }

            grid = restored;
            _restoredGrids[key] = restored.Owner;
            Log.Info($"Restored persisted grid for POI '{key}'.");
            return true;
        }
        catch (Exception e)
        {
            _gridFallbacks.TryAdd(key, false);
            if (result != null)
                _mapLoader.Delete(result);

            Log.Error($"Grid restore failed for '{key}'. Using the base layout and preserving the saved snapshot: {e}");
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

        var snapshot = new GridSnapshot(data, Rules);
        var slots = new PartSlots(_prototypes);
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
                snapshot.IndexPrototype(proto.Value, resolved.Components, emptySolutions: EmptySolutions(resolved),
                    slotFills: LegacyFills(resolved, slots));
                DisableStartupDefaults(group, resolved, snapshot.Rules);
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

    private void DisableStartupDefaults(MappingDataNode group, EntityPrototype prototype, PoiPersistenceRulesPrototype rules)
    {
        foreach (var (type, fields) in rules.DisableOnRestore)
        {
            if (!prototype.Components.ContainsKey(type) || !_prototypes.GetPrototypeData(prototype).TryGetValue(type, out var data))
                continue;

            foreach (var field in fields)
            {
                if (!data.TryGet<ValueDataNode>(field, out var flag) || !flag.AsBool())
                    continue;

                foreach (MappingDataNode entity in group.Get<SequenceDataNode>("entities"))
                {
                    if (entity.TryGet<SequenceDataNode>("missingComponents", out var missing) && IsMissing(missing, type))
                        continue;

                    GetOrAddComponent(entity, type)[field] = new ValueDataNode("false");
                }
            }
        }
    }

    private MappingDataNode? EmptySolutions(EntityPrototype prototype)
    {
        if (!prototype.Components.TryGetValue("SolutionContainerManager", out var manager))
            return null;

        var data = _serialization.WriteValueAs<MappingDataNode>(manager.Component.GetType(), manager.Component);
        if (!data.TryGet<MappingDataNode>("solutions", out var solutions))
            return null;

        var filled = false;
        foreach (var (_, entry) in solutions)
        {
            if (entry is MappingDataNode solution && solution.TryGet<SequenceDataNode>("reagents", out var reagents) && reagents.Count > 0)
            {
                reagents.Clear();
                filled = true;
            }
        }

        return filled ? solutions : null;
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

        var groups = data.Get<SequenceDataNode>("entities");
        if (excluded.Count != 0)
            ExcludeDescendants(groups, excluded);
        if (excluded.Contains(gridId))
            throw new InvalidDataException("Cannot remove the root POI grid.");

        nullspace.Clear();
        foreach (MappingDataNode group in groups)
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
                ResetComponents(entity, components, prototype, snapshot.Rules, id == gridId, excluded, prototypes, berths);
            }
        }
        return berths;
    }

    private static void ExcludeDescendants(SequenceDataNode groups, HashSet<string> excluded)
    {
        var children = new Dictionary<string, List<string>>();
        foreach (MappingDataNode group in groups)
        foreach (MappingDataNode entity in group.Get<SequenceDataNode>("entities"))
        {
            if (!entity.TryGet<SequenceDataNode>("components", out var components))
                continue;

            foreach (MappingDataNode component in components)
            {
                if (component.Get<ValueDataNode>("type").Value != "Transform" ||
                    !component.TryGet<ValueDataNode>("parent", out var parent))
                    continue;

                if (!children.TryGetValue(parent.Value, out var ids))
                    children[parent.Value] = ids = new();
                ids.Add(entity.Get<ValueDataNode>("uid").Value);
                break;
            }
        }

        var pending = new Queue<string>(excluded);
        while (pending.TryDequeue(out var id))
        {
            if (!children.TryGetValue(id, out var ids))
                continue;

            foreach (var child in ids)
            {
                if (excluded.Add(child))
                    pending.Enqueue(child);
            }
        }
    }

    private static void ResetComponents(MappingDataNode entity, SequenceDataNode? components, PrototypeState prototype,
        PoiPersistenceRulesPrototype rules, bool grid, HashSet<string> excluded, IPrototypeManager? prototypes, HashSet<Guid> berths)
    {
        MappingDataNode? supplier = null;
        MappingDataNode? store = null;
        var hasSavedSlots = false;
        for (var i = (components?.Count ?? 0) - 1; components != null && i >= 0; i--)
        {
            var component = (MappingDataNode) components[i];
            var type = component.Get<ValueDataNode>("type").Value;
            if (rules.SuppressFills.Contains(type) || rules.ResetComponents.Contains(type) || prototype.Resets?.Contains(type) == true)
            {
                components.RemoveAt(i);
                continue;
            }

            if (rules.ResetFields.TryGetValue(type, out var fields))
            {
                foreach (var field in fields)
                    component.Remove(field);
            }

            if (prototypes != null && rules.DisableOnRestore.TryGetValue(type, out var flags))
            {
                foreach (var field in flags)
                {
                    if (component.TryGet<ValueDataNode>(field, out var flag))
                        flag.Value = "false";
                }
            }

            if (rules.RemoveMissingReferences.TryGetValue(type, out var references))
            {
                foreach (var field in references)
                    RemoveMissingReferences(component, field, excluded);
            }

            switch (type)
            {
                case "ContainerContainer":
                    if (!component.TryGet<MappingDataNode>("containers", out var slots))
                    {
                        components.RemoveAt(i);
                        break;
                    }
                    hasSavedSlots = true;
                    foreach (var (_, slot) in slots)
                    {
                        if (slot is not MappingDataNode container)
                            continue;
                        RemoveMissingReferences(container, "ent", excluded);
                        RemoveMissingReferences(container, "ents", excluded);
                    }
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
                case "AmeController":
                    prototype.Controller = true;
                    break;
                case "PowerSupplier":
                    supplier = component;
                    break;
                case "UseDelay" when component.TryGet<MappingDataNode>("delays", out var delays):
                    foreach (var (_, entry) in delays)
                    {
                        if (entry is not MappingDataNode delay)
                            continue;

                        delay.Remove("startTime");
                        delay.Remove("endTime");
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
            }
        }

        entity.TryGet<SequenceDataNode>("missingComponents", out var missing);
        if (missing != null && prototype.Resets != null)
        {
            for (var i = missing.Count - 1; i >= 0; i--)
            {
                if (prototype.Resets.Contains(missing.Cast<ValueDataNode>(i).Value))
                    missing.RemoveAt(i);
            }
        }

        if (hasSavedSlots && prototypes != null)
            GetOrAddComponent(entity, "ConstructionPartsLoaded");

        if (prototype.Fills is { Length: > 0 } fills)
        {
            if (missing == null)
            {
                missing = new SequenceDataNode();
                entity.Add("missingComponents", missing);
            }

            foreach (var fill in fills)
            {
                if (fill == "ContainerFill" && !hasSavedSlots && prototype.SlotFills != null)
                {
                    missing.Remove(new ValueDataNode(fill));
                    components ??= AddComponents(entity);
                    components.Add(new MappingDataNode
                    {
                        { "type", fill },
                        { "containers", prototype.SlotFills.Copy() },
                    });
                    continue;
                }

                if (!IsMissing(missing, fill))
                    missing.Add(new ValueDataNode(fill));
            }
        }

        if (prototype.EmptySolutions != null && prototype.Resets?.Contains("SolutionContainerManager") == true)
        {
            components ??= AddComponents(entity);
            components.Add(new MappingDataNode
            {
                { "type", "SolutionContainerManager" },
                { "solutions", prototype.EmptySolutions.Copy() },
            });
        }

        if (store == null && prototype.Store && !IsMissing(missing, "Store"))
        {
            components ??= AddComponents(entity);
            store = new MappingDataNode { { "type", "Store" } };
            components.Add(store);
        }

        if (store != null && !store.Has("balance"))
            store.Add("balance", prototype.Balance?.Copy() ?? new MappingDataNode());

        if (prototype.Controller && !IsMissing(missing, "AmeController"))
            supplier?.Remove("supplyRate");
    }

    private static MappingDataNode GetOrAddComponent(MappingDataNode entity, string type)
    {
        if (!entity.TryGet<SequenceDataNode>("components", out var components))
            components = AddComponents(entity);

        foreach (MappingDataNode component in components)
        {
            if (component.Get<ValueDataNode>("type").Value == type)
                return component;
        }

        var added = new MappingDataNode { { "type", type } };
        components.Add(added);
        return added;
    }

    private static SequenceDataNode AddComponents(MappingDataNode entity)
    {
        var components = new SequenceDataNode();
        entity.Add("components", components);
        return components;
    }

    private static void RemoveMissingReferences(MappingDataNode component, string field, HashSet<string> excluded)
    {
        if (!component.TryGet<DataNode>(field, out var node))
            return;

        switch (node)
        {
            case ValueDataNode id when id.Value == "invalid" || excluded.Contains(id.Value):
                component.Remove(field);
                break;
            case SequenceDataNode ids:
                for (var i = ids.Count - 1; i >= 0; i--)
                {
                    if (ids[i] is ValueDataNode value && (value.Value == "invalid" || excluded.Contains(value.Value)))
                        ids.RemoveAt(i);
                }
                break;
            case MappingDataNode links:
                links.Remove("invalid");
                foreach (var removed in excluded)
                    links.Remove(removed);
                break;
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
