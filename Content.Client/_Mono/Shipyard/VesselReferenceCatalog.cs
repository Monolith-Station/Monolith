using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Client.Shuttles.UI;
using Content.Shared._Mono.GridEdgeMarker;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using YamlDotNet.RepresentationModel;

namespace Content.Client._Mono.Shipyard;

internal sealed partial class VesselReferenceCatalog
{
    [Dependency] private ILogManager _log = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private ILocalizationManager _loc = default!;

    private Dictionary<ResPath, VesselLoadout?> _cache = new();
    private List<EquipmentCategory> _loadoutCategories = new();
    private HashSet<string> _equipmentIds = new();
    private Dictionary<string, (Vector2 Begin, Vector2 End)> _markerShapes = new();
    public List<EquipmentCategory> Categories { get; } = new();
    public List<VesselReferenceEntry> Vessels { get; }
    public string _hullmodCategoryName = "";

    public VesselReferenceCatalog()
    {
        IoCManager.InjectDependencies(this);
        IndexEquipment();
        Vessels = _protos.EnumeratePrototypes<VesselPrototype>()
            .Where(v => !v.Abstract)
            .Select(v => new VesselReferenceEntry(v,
                Localize("vessel-reference-shipyard", v.Group),
                Localize("shipyard-console-category", v.Category),
                string.Join(", ", v.Classes.Select(c => Localize("shipyard-console-class", c))),
                string.Join(", ", v.Engines.Select(e => Localize("shipyard-console-engine", e)))))
            .OrderBy(e => e.Shipyard).ThenBy(e => e.Vessel.Category).ThenBy(e => e.Vessel.Name).ToList();
    }

    internal sealed record EquipmentCategory(string Name, List<EntityPrototype> Items);

    private void IndexEquipment()
    {
        ProtoId<EntityCategoryPrototype> hiddenId = "HideUnitReference";
        ProtoId<EntityCategoryPrototype> presetId = "UnitReferencePreset";
        var hidden = _protos.Index(hiddenId);
        var preset = _protos.Index(presetId);
        var ammoSources = new List<EntityPrototype>();
        var categories = _protos.EnumeratePrototypes<VesselReferenceCategoryPrototype>()
            .OrderBy(c => c.Priority).ThenBy(c => c.ID).ToArray();
        var items = categories.ToDictionary(c => c.ID, _ => new List<EntityPrototype>());
        foreach (var proto in _protos.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract || proto.Categories.Contains(hidden))
                continue;

            if (proto.TryComp<GridEdgeMarkerComponent>(out var marker, _factory))
                _markerShapes[proto.ID] = (marker.Begin, marker.End);

            if (proto.Components.ContainsKey("CartridgeAmmo") || proto.Components.ContainsKey("BallisticAmmoProvider") ||
                proto.Components.ContainsKey("Ammo"))
                ammoSources.Add(proto);

            foreach (var category in categories)
            {
                if(category.ComponentTypes == null)
                    continue;
                foreach (var component in category.ComponentTypes)
                {
                    if (!proto.Components.ContainsKey(component))
                        continue;

                    _equipmentIds.Add(proto.ID);
                    items[category.ID].Add(proto);
                    break;
                }
            }
        }

        foreach (var category in categories)
        {
            if(category.ComponentTypes == null) //hullmods
            {
                _hullmodCategoryName = _loc.GetString(category.Name);
                continue;
            }
            var matches = items[category.ID];
            if (matches.Count == 0)
                continue;

            var sorted = matches.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.ID).ToList();
            var name = _loc.GetString(category.Name);
            _loadoutCategories.Add(new EquipmentCategory(name, sorted));
            var models = sorted.Where(p => !p.Categories.Contains(preset)).ToList();
            if (models.Count > 0)
                Categories.Add(new EquipmentCategory(name, models));
        }

        IndexAmmunition(ammoSources, hidden);
    }

    private string Localize(string prefix, Enum value)
    {
        return _loc.TryGetString($"{prefix}-{value}", out var text) ? text : value.ToString();
    }

    public async Task<VesselLoadout?> Load(VesselPrototype vessel)
    {
        var path = vessel.ShuttlePath;
        if (path == default)
            return null;
        if (_cache.TryGetValue(path, out var cached))
            return cached;

        try
        {
            var map = await Task.Run(() => ReadMap(path));
            if (map == null)
                return _cache[path] = null;

            var groups = new List<ReferenceGroup>();
            foreach (var category in _loadoutCategories)
            {
                var items = new List<ReferenceEquipment>();
                foreach (var proto in category.Items)
                {
                    if (map.Entities.TryGetValue(proto.ID, out var instances))
                        items.Add(new ReferenceEquipment(proto, instances.Count, instances.Positions));
                }

                if (items.Count > 0)
                    groups.Add(new ReferenceGroup(category.Name, items));
            }
            List<string> hullmods = [];
            if(_hullmodCategoryName != null)
            {
                foreach(var key in vessel.AddComponents.Keys){
                    // _log.GetSawmill("unitref").Debug($"VESSELCOMP DETECTED: {key}");
                    if(_loc.TryGetString($"vessel-reference-hullmod-{key}", out var name) && _loc.TryGetString($"vessel-reference-hullmod-description-{key}", out var description))
                        hullmods.Add(key);
                }
            }

            return _cache[path] = new VesselLoadout(groups, map.Layout, hullmods);
        }
        catch (Exception ex)
        {
            _log.GetSawmill("unitref").Warning($"Unable to read unit reference map {path}: {ex.Message}");
            return _cache[path] = null;
        }
    }

    private sealed class MapData
    {
        public Dictionary<string, Instances> Entities = new();
        public GridDrawData Layout = new();
    }

    private sealed class Instances
    {
        public int Count;
        public List<Vector2> Positions = new();
    }

    private MapData? ReadMap(ResPath path)
    {
        var documents = _resources.ContentFileReadYaml(path).Documents;
        if (documents.Count != 1 || documents[0].RootNode is not YamlMappingNode root ||
            !root.TryGetNode("entities", out var entities) || entities is not YamlSequenceNode groups)
            return null;

        var map = new MapData();
        var grid = root.TryGetNode("grids", out var grids) && grids is YamlSequenceNode { Children.Count: 1 } ids
            ? (ids.Children[0] as YamlScalarNode)?.Value
            : null;

        var tileSize = 1;
        if (grid != null)
            map.Layout = ReadHull(root, groups, grid, out tileSize);

        foreach (var node in groups)
        {
            if (node is not YamlMappingNode group || Scalar(group, "proto") is not { Length: > 0 } id ||
                !group.TryGetNode("entities", out var children) || children is not YamlSequenceNode members)
                continue;

            var isMarker = _markerShapes.TryGetValue(id, out var shape);
            if (!isMarker && !_equipmentIds.Contains(id))
                continue;

            foreach (var child in members)
            {
                if (child is not YamlMappingNode entity || !int.TryParse(Scalar(entity, "uid"), out var uid) || uid <= 0)
                    continue;

                if (isMarker)
                {
                    if (grid != null && TryPosition(entity, grid, out var origin, out var transform))
                    {
                        var rotation = ReadRotation(transform);
                        map.Layout.Vertices.Add(origin + rotation.RotateVec(shape.Begin) * tileSize);
                        map.Layout.Vertices.Add(origin + rotation.RotateVec(shape.End) * tileSize);
                    }
                    continue;
                }

                if (!map.Entities.TryGetValue(id, out var instances))
                    map.Entities[id] = instances = new Instances();
                instances.Count++;
                if (grid != null && TryPosition(entity, grid, out var position, out _))
                    instances.Positions.Add(position);
            }
        }

        return map;
    }

    private static string? Scalar(YamlMappingNode node, string key)
    {
        return node.TryGetNode(key, out var value) ? (value as YamlScalarNode)?.Value : null;
    }

    private static bool TryPosition(YamlMappingNode entity, string grid, out Vector2 position, out YamlMappingNode transform)
    {
        position = default;
        transform = default!;
        if (!entity.TryGetNode("components", out var components) || components is not YamlSequenceNode sequence)
            return false;

        foreach (var node in sequence)
        {
            if (node is not YamlMappingNode component || Scalar(component, "type") != "Transform")
                continue;

            if (Scalar(component, "parent") != grid || Scalar(component, "pos") is not { } pos)
                return false;

            var comma = pos.IndexOf(',');
            if (comma < 0 || !float.TryParse(pos.AsSpan(0, comma), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !float.TryParse(pos.AsSpan(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !float.IsFinite(x) || !float.IsFinite(y))
                return false;

            transform = component;
            position = new Vector2(x, y);
            return true;
        }

        return false;
    }
}
