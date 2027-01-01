using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Content.Server.Storage.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.AmmoLoader;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private MapLoaderSystem _loadingMaps = default!;
    [Dependency] private ISerializationManager _loadingSerializer = default!;
    [Dependency] private ITileDefinitionManager _loadingTiles = default!;

    internal sealed class LoadingMap
    {
        public HashSet<(string Host, int X, int Y)> Hosts = new();
        public Dictionary<string, int> SpareCapacity = new();
        public HashSet<Vector2i> Tiles = new();
        public Dictionary<string, List<Vector2i>> Storage = new();
    }

    private Dictionary<VesselPrototype, LoadingMap> _loadingHosts = new();

    internal bool TryGetLoadingMap(VesselPrototype vessel, [NotNullWhen(true)] out LoadingMap? mapped)
    {
        if (!_loadingHosts.TryGetValue(vessel, out mapped))
        {
            mapped = new();
            var duplicates = new HashSet<(string, int, int)>();
            try
            {
                if (!_loadingMaps.TryReadFile(vessel.ShuttlePath, out var map) ||
                    !map.TryGet<SequenceDataNode>("grids", out var grids) || grids.Count != 1 || grids[0] is not ValueDataNode grid)
                    return false;
                var groups = map.Get<SequenceDataNode>("entities");
                var root = groups.Cast<MappingDataNode>()
                    .SelectMany(group => group.Get<SequenceDataNode>("entities").Cast<MappingDataNode>())
                    .First(entity => entity.Get<ValueDataNode>("uid").Value == grid.Value);
                var gridData = root.Get<SequenceDataNode>("components").OfType<MappingDataNode>()
                    .Single(component => component.Get<ValueDataNode>("type").Value == "MapGrid");
                if (!ReadLoadingTiles(map, gridData, mapped.Tiles))
                    return false;
                foreach (MappingDataNode group in groups)
                {
                    if (!group.TryGet<ValueDataNode>("proto", out var id) || string.IsNullOrWhiteSpace(id.Value) ||
                        !EngineeringPrototype(id.Value, out var proto) || !IsLoadingHost(proto))
                        continue;
                    if (proto.TryComp<EntityStorageComponent>(out var storage, Factory))
                        mapped.SpareCapacity[proto.ID] = SpareCapacity(proto, storage.Capacity);
                    foreach (MappingDataNode entity in group.Get<SequenceDataNode>("entities"))
                    {
                        var transform = entity.Get<SequenceDataNode>("components").OfType<MappingDataNode>()
                            .FirstOrDefault(c => c.Get<ValueDataNode>("type").Value == "Transform");
                        if (transform == null || !transform.TryGet<ValueDataNode>("parent", out var parent) || parent.Value != grid.Value)
                            continue;
                        var pos = transform.TryGet<ValueDataNode>("pos", out var node) ? _loadingSerializer.Read<Vector2>(node) : Vector2.Zero;
                        var tile = new Vector2i((int) MathF.Floor(pos.X), (int) MathF.Floor(pos.Y));
                        var key = (proto.ID, tile.X, tile.Y);
                        if (!mapped.Hosts.Add(key))
                            duplicates.Add(key);
                        else if (storage != null && mapped.Tiles.Contains(tile))
                        {
                            if (!mapped.Storage.TryGetValue(proto.ID, out var slots))
                                mapped.Storage.Add(proto.ID, slots = new());
                            slots.Add(tile);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning($"Couldn't check drydock hosts for {vessel.ID}: {e.Message}");
                return false;
            }
            mapped.Hosts.ExceptWith(duplicates);
            _loadingHosts.Add(vessel, mapped);
        }
        return true;
    }

    private int SpareCapacity(EntityPrototype proto, int capacity)
    {
        if (!proto.TryComp<StorageFillComponent>(out var fill, Factory))
            return capacity;

        int MaxStock(EntitySpawnEntry entry)
        {
            if (entry.SpawnProbability <= 0 || entry.PrototypeId is not { } id ||
                !_prototypes.TryIndex(id, out var item) || IsArmSpare(item))
                return 0;
            return Math.Max(entry.Amount, entry.MaxAmount - 1);
        }

        var entries = EntitySpawnCollection.CollectOrGroups(fill.Contents, out var groups);
        foreach (var entry in entries)
            capacity -= MaxStock(entry);
        foreach (var group in groups)
            capacity -= group.Entries.Max(MaxStock);
        return Math.Max(0, capacity);
    }

    private static bool CanRestoreHosts(LoadingMap mapped, HullLoading load)
    {
        foreach (var (key, present, _) in load.Arms)
        {
            if (!present)
                continue;
            if (key.Kind == "spare" && !mapped.Tiles.Contains(new Vector2i(key.X, key.Y)))
                return false;
            if (!key.Path.StartsWith("loose/", StringComparison.Ordinal) && !mapped.Hosts.Contains((key.Host, key.X, key.Y)))
                return false;
        }
        foreach (var machine in load.Engineering)
        {
            var key = machine.Key;
            if (machine.Present && !mapped.Hosts.Contains((key.Host, key.X, key.Y)))
                return false;
        }
        return true;
    }

    private bool ReadLoadingTiles(MappingDataNode map, MappingDataNode grid, HashSet<Vector2i> tiles)
    {
        var occupied = new Dictionary<int, bool>();
        foreach (var (key, node) in map.Get<MappingDataNode>("tilemap"))
        {
            var name = ((ValueDataNode) node).Value;
            var target = _prototypes.TryIndex<TileAliasPrototype>(name, out var alias) ? alias.Target : name;
            if (_loadingTiles.TryGetDefinition(target, out var definition))
                occupied.Add(int.Parse(key, CultureInfo.InvariantCulture), definition.TileId != Tile.Empty.TypeId);
        }

        var size = grid.TryGet<ValueDataNode>("chunkSize", out var chunkSize)
            ? chunkSize.AsInt()
            : MapGridComponent.DefaultChunkSize;
        foreach (var (index, node) in grid.Get<MappingDataNode>("chunks"))
        {
            var chunk = (MappingDataNode) node;
            var side = chunk.TryGet<ValueDataNode>("size", out var length) ? length.AsInt() : MapGridComponent.DefaultChunkSize;
            if (size <= 0 || side != size)
                return false;
            var origin = _loadingSerializer.Read<Vector2i>(new ValueDataNode(index)) * size;
            var version = chunk.TryGet<ValueDataNode>("version", out var format) ? format.AsInt() : 1;
            var stride = version < 6 ? 4 : version == 6 ? 6 : 7;
            var bytes = Convert.FromBase64String(chunk.Get<ValueDataNode>("tiles").Value);
            if (version > 7 || bytes.Length != (long) size * size * stride)
                return false;
            for (var offset = 0; offset < bytes.Length; offset += stride)
            {
                var data = bytes.AsSpan(offset);
                var id = version < 6
                    ? BinaryPrimitives.ReadUInt16LittleEndian(data)
                    : BinaryPrimitives.ReadInt32LittleEndian(data);
                if (occupied[id])
                {
                    var cell = offset / stride;
                    tiles.Add(origin + new Vector2i(cell % size, cell / size));
                }
            }
        }
        return true;
    }

    private bool IsLoadingHost(EntityPrototype proto)
        => EngineeringKind(proto) != null || IsArmGun(proto) || proto.HasComp<HardpointComponent>(Factory) ||
           proto.HasComp<AmmoLoaderComponent>(Factory) || proto.HasComp<EntityStorageComponent>(Factory);
}
