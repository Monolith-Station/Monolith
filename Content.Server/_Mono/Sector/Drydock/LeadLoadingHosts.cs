using System.Linq;
using System.Numerics;
using Content.Server.Storage.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.AmmoLoader;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private MapLoaderSystem _loadingMaps = default!;
    [Dependency] private ISerializationManager _loadingSerializer = default!;

    private Dictionary<VesselPrototype, HashSet<(string, int, int)>> _loadingHosts = new();

    private bool CanRestoreHosts(VesselPrototype vessel, HullLoading load)
    {
        if (!_loadingHosts.TryGetValue(vessel, out var mapped))
        {
            mapped = [];
            var duplicates = new HashSet<(string, int, int)>();
            try
            {
                if (!_loadingMaps.TryReadFile(vessel.ShuttlePath, out var map) ||
                    !map.TryGet<SequenceDataNode>("grids", out var grids) || grids.Count != 1 || grids[0] is not ValueDataNode grid)
                    return false;
                foreach (MappingDataNode group in map.Get<SequenceDataNode>("entities"))
                {
                    if (!group.TryGet<ValueDataNode>("proto", out var id) || string.IsNullOrWhiteSpace(id.Value) ||
                        !EngineeringPrototype(id.Value, out var proto) || !IsLoadingHost(proto))
                        continue;
                    foreach (MappingDataNode entity in group.Get<SequenceDataNode>("entities"))
                    {
                        var transform = entity.Get<SequenceDataNode>("components").OfType<MappingDataNode>()
                            .FirstOrDefault(c => c.Get<ValueDataNode>("type").Value == "Transform");
                        if (transform == null || !transform.TryGet<ValueDataNode>("parent", out var parent) || parent.Value != grid.Value)
                            continue;
                        var pos = transform.TryGet<ValueDataNode>("pos", out var node) ? _loadingSerializer.Read<Vector2>(node) : Vector2.Zero;
                        var key = (proto.ID, (int) MathF.Floor(pos.X), (int) MathF.Floor(pos.Y));
                        if (!mapped.Add(key))
                            duplicates.Add(key);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning($"Couldn't check drydock hosts for {vessel.ID}: {e.Message}");
                return false;
            }
            mapped.ExceptWith(duplicates);
            _loadingHosts.Add(vessel, mapped);
        }
        foreach (var (key, present, _) in load.Arms)
        {
            if (present && !key.Path.StartsWith("loose/", StringComparison.Ordinal) && !mapped.Contains((key.Host, key.X, key.Y)))
                return false;
        }
        foreach (var machine in load.Engineering)
        {
            var key = machine.Key;
            if (machine.Present && !mapped.Contains((key.Host, key.X, key.Y)))
                return false;
        }
        return true;
    }

    private bool IsLoadingHost(EntityPrototype proto)
        => EngineeringKind(proto) != null || IsArmGun(proto) || proto.HasComp<HardpointComponent>(Factory) ||
           proto.HasComp<AmmoLoaderComponent>(Factory) || proto.HasComp<EntityStorageComponent>(Factory);
}
