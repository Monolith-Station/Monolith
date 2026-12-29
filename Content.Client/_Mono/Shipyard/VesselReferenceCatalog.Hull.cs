using System.Buffers.Binary;
using System.Globalization;
using Content.Client.Shuttles.UI;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Utility;
using YamlDotNet.RepresentationModel;

namespace Content.Client._Mono.Shipyard;

internal sealed partial class VesselReferenceCatalog
{
    [Dependency] private ITileDefinitionManager _tiles = default!;

    private GridDrawData ReadHull(YamlMappingNode root, YamlSequenceNode groups, string grid, out int tileSize)
    {
        tileSize = 1;
        var mesh = new GridDrawData();
        if (FindGrid(groups, grid) is not { } component ||
            !component.TryGetNode("chunks", out var data) || data is not YamlMappingNode chunks ||
            !root.TryGetNode("tilemap", out var palette) || palette is not YamlMappingNode tileMap)
            return mesh;

        if (ushort.TryParse(Scalar(component, "tileSize"), out var scale) && scale > 0)
            tileSize = scale;

        var definitions = new Dictionary<int, ContentTileDefinition>();
        foreach (var (key, value) in tileMap)
        {
            if (key is YamlScalarNode index && int.TryParse(index.Value, out var id) &&
                value is YamlScalarNode { Value: { } name } && _tiles.TryGetDefinition(name, out var definition) &&
                definition is ContentTileDefinition { TileId: not 0 } tile)
                definitions[id] = tile;
        }

        var geometry = new BaseShuttleControl.RadarTileGeometry();
        var bytes = Array.Empty<byte>();
        foreach (var (_, value) in chunks)
        {
            if (value is not YamlMappingNode chunk || Scalar(chunk, "tiles") is not { } encoded ||
                Scalar(chunk, "ind") is not { } indices ||
                !ushort.TryParse(Scalar(chunk, "size") ?? "16", out var size) || size == 0 ||
                !int.TryParse(Scalar(chunk, "version") ?? "1", out var version))
                continue;

            var comma = indices.IndexOf(',');
            if (comma < 0 || !int.TryParse(indices.AsSpan(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(indices.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
                continue;

            var stride = version switch { 7 => 7, 6 => 6, > 0 and < 6 => 4, _ => 0 };
            var length = (long) size * size * stride;
            if (stride == 0 || length > encoded.Length)
                continue;
            if (bytes.Length < length)
                bytes = new byte[(int) length];
            if (!Convert.TryFromBase64String(encoded, bytes, out var written) || written != length)
                continue;

            var origin = new Vector2i(x, y) * size;
            for (var i = 0; i < written; i += stride)
            {
                var id = version < 6
                    ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i))
                    : BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i));
                if (!definitions.TryGetValue(id, out var def))
                    continue;

                var cell = i / stride;
                geometry.Add(origin + new Vector2i(cell % size, cell / size), def);
            }
            geometry.BuildFill(mesh, origin, origin + size, tileSize);
        }
        geometry.BuildEdges(mesh, tileSize);
        return mesh;
    }

    private static YamlMappingNode? FindGrid(YamlSequenceNode groups, string grid)
    {
        foreach (var node in groups)
        {
            if (node is not YamlMappingNode group || !group.TryGetNode("entities", out var children) ||
                children is not YamlSequenceNode members)
                continue;

            foreach (var child in members)
            {
                if (child is not YamlMappingNode entity || Scalar(entity, "uid") != grid ||
                    !entity.TryGetNode("components", out var components) || components is not YamlSequenceNode sequence)
                    continue;

                foreach (var entry in sequence)
                {
                    if (entry is YamlMappingNode component && Scalar(component, "type") == "MapGrid")
                        return component;
                }
            }
        }
        return null;
    }

    private static Angle ReadRotation(YamlMappingNode transform)
    {
        if (Scalar(transform, "rot") is not { } text)
            return Angle.Zero;

        var radians = text.EndsWith(" rad", StringComparison.Ordinal);
        var number = radians ? text.AsSpan(0, text.Length - 4) : text.AsSpan();
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var angle) || !double.IsFinite(angle))
            return Angle.Zero;

        return radians ? new Angle(angle) : Angle.FromDegrees(angle);
    }
}
