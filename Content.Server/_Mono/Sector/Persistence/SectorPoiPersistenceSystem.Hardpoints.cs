using System.Linq;
using System.Numerics;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private ISerializationManager _serialization = default!;

    private Dictionary<string, List<StoredHardpoint>> _legacyHardpoints = new();

    private List<StoredHardpoint> LegacyHardpoints(VesselPrototype vessel)
    {
        if (_legacyHardpoints.TryGetValue(vessel.ID, out var cached))
            return new(cached);

        var slots = new List<StoredHardpoint>();
        _legacyHardpoints[vessel.ID] = slots;
        try
        {
            if (!_mapLoader.TryReadFile(vessel.ShuttlePath, out var map) ||
                !map.TryGet<SequenceDataNode>("grids", out var grids) || grids.Count != 1 || grids[0] is not ValueDataNode grid)
                return [];

            var mounts = new Dictionary<Vector2i, string>();
            var guns = new Dictionary<Vector2i, EntityPrototype>();
            foreach (MappingDataNode group in map.Get<SequenceDataNode>("entities"))
            {
                if (!group.TryGet<ValueDataNode>("proto", out var id) || string.IsNullOrWhiteSpace(id.Value) ||
                    ResolveSavedEntity(id.Value) is not { } proto)
                    continue;

                var mount = proto.HasComp<HardpointComponent>(Factory);
                if (!mount && !proto.HasComp<HardpointAnchorableOnlyComponent>(Factory))
                    continue;

                foreach (MappingDataNode entity in group.Get<SequenceDataNode>("entities"))
                {
                    var transform = entity.Get<SequenceDataNode>("components").OfType<MappingDataNode>()
                        .FirstOrDefault(c => c.Get<ValueDataNode>("type").Value == "Transform");
                    if (transform == null || !transform.TryGet<ValueDataNode>("parent", out var parent) || parent.Value != grid.Value ||
                        !transform.TryGet<ValueDataNode>("pos", out var pos) ||
                        transform.TryGet<ValueDataNode>("anchored", out var anchored) && !_serialization.Read<bool>(anchored))
                        continue;

                    var point = _serialization.Read<Vector2>(pos);
                    var tile = new Vector2i((int) MathF.Floor(point.X), (int) MathF.Floor(point.Y));
                    if (mount)
                        mounts[tile] = proto.ID;
                    else
                        guns[tile] = proto;
                }
            }

            foreach (var (tile, mount) in mounts)
            {
                if (guns.TryGetValue(tile, out var gun) && !StoredHardpoint.CanStore(gun, Factory))
                    continue;
                slots.Add(new StoredHardpoint { X = tile.X, Y = tile.Y, Mount = mount, Gun = gun?.ID });
            }
        }
        catch (Exception e)
        {
            Log.Warning($"Cannot read original hardpoints for '{vessel.ID}': {e.Message}");
        }
        return new(slots);
    }
}
