using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Layers;

namespace Content.Shared._Mono.Radar;

public sealed class RadarTerrainSampler
{
    private readonly SharedBiomeSystem.BiomeSampler _terrain;
    private readonly Color[] _colors;
    private readonly bool _includeEntities;
    public readonly Dictionary<string, Color> EntityColors = new();

    public RadarTerrainSampler(CompiledBiome biome, bool includeEntities = true, float wrapSize = 0f)
    {
        _terrain = new(biome, wrapSize);
        _includeEntities = includeEntities;
        _colors = new Color[biome.AllLayers.Count];
        foreach (var layer in biome.AllLayers)
        {
            if (layer.TileDef is { } tile)
                _colors[layer.Id] = tile.RadarColor.WithAlpha(0.55f);
            else if (layer.Source is BiomeEntityLayer entity)
            {
                _colors[layer.Id] = entity.RadarColor.WithAlpha(0.75f);
                foreach (var prototype in entity.Entities)
                    EntityColors[prototype] = _colors[layer.Id];
            }
        }
    }

    public uint Sample(int x, int y) => Sample(x, y, out _, out _);

    public uint[] SampleGrid(RadarTerrainChunk chunk)
    {
        var pixels = new uint[RadarTerrainChunk.Size * RadarTerrainChunk.Size];
        var samples = new float[_terrain.Compiled.AllLayers.Count];
        var origin = chunk.Origin;
        for (var y = 0; y < RadarTerrainChunk.Size; y++)
        for (var x = 0; x < RadarTerrainChunk.Size; x++)
        {
            Array.Fill(samples, float.NaN);
            pixels[y * RadarTerrainChunk.Size + x] = Sample(origin.X + x * chunk.Step, origin.Y + y * chunk.Step,
                out _, out _, samples);
        }
        return pixels;
    }

    public uint Sample(int x, int y, out int tile, out Color ground, float[]? samples = null)
    {
        ground = SampleTile(x, y, out tile, samples);
        var entity = SampleEntity(x, y, tile, samples);
        return Pack(entity.A != 0 ? entity : ground);
    }

    public static uint Pack(Color color)
    {
        return (uint)(color.R * 255f) | (uint)(color.G * 255f) << 8 |
            (uint)(color.B * 255f) << 16 | (uint)(color.A * 255f) << 24;
    }

    public Color SampleTile(int x, int y, out int tile, float[]? samples = null)
    {
        var layer = _terrain.GetTileLayer(new Vector2i(x, y), samples);
        if (layer?.TileDef is { } def)
        {
            tile = def.TileId;
            return _colors[layer.Id];
        }

        tile = 0;
        return Color.Transparent;
    }

    public Color SampleEntity(int x, int y, int tile, float[]? samples = null)
    {
        if (!_includeEntities || tile == 0)
            return Color.Transparent;

        return CompiledBiome.TryGetEntityLayer(_terrain.Compiled.Layers, new Vector2i(x, y), tile,
            out var layer, _terrain.Wrap, samples) && layer != null
            ? _colors[layer.Id]
            : Color.Transparent;
    }
}
