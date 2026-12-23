using Content.Shared.Parallax.Biomes.Layers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared.Parallax.Biomes;

[ByRefEvent]
public readonly record struct BiomeTerrainChangedEvent(EntityUid Map);

public abstract partial class SharedBiomeSystem
{
    public void SetEnabled(Entity<BiomeComponent?> ent, bool enabled = true)
    {
        if (!Resolve(ent, ref ent.Comp) || ent.Comp.Enabled == enabled)
            return;

        ent.Comp.Enabled = enabled;
        Dirty(ent, ent.Comp);
    }

    public void SetSeed(EntityUid uid, BiomeComponent component, int seed, bool dirty = true)
    {
        component.Seed = seed;
        TerrainChanged(uid, component);

        if (dirty)
            Dirty(uid, component);
    }

    public void ClearTemplate(EntityUid uid, BiomeComponent component, bool dirty = true)
    {
        component.Layers.Clear();
        component.Template = null;
        component.TemplateInitialized = false;
        component.PointOfInterestRooms.Clear();
        component.PointOfInterestTiles.Clear();
        TerrainChanged(uid, component);

        if (dirty)
            Dirty(uid, component);
    }

    public void SetTemplate(EntityUid uid, BiomeComponent component, BiomeTemplatePrototype template, bool dirty = true)
    {
        var layers = CopyLayers(template, new HashSet<string>());
        component.Layers.Clear();
        component.Template = template.ID;
        component.Layers.AddRange(layers);
        component.TemplateInitialized = true;
        component.PointOfInterestRooms = new(template.PointOfInterestRooms);
        component.PointOfInterestTiles = new(template.PointOfInterestTiles);
        component.PointOfInterestSpacing = template.PointOfInterestSpacing;
        TerrainChanged(uid, component);

        if (dirty)
            Dirty(uid, component);
    }

    private List<IBiomeLayer> CopyLayers(BiomeTemplatePrototype template, HashSet<string> visiting)
    {
        if (!visiting.Add(template.ID))
            throw new InvalidOperationException($"Recursive biome template: {template.ID}");

        var layers = _biomeSerialization.CreateCopy(template.Layers, notNullableOverride: true);
        foreach (var layer in layers)
        {
            if (layer is BiomeMetaLayer meta)
                meta.Layers = CopyLayers(ProtoManager.Index<BiomeTemplatePrototype>(meta.Template), visiting);
        }

        visiting.Remove(template.ID);
        return layers;
    }

    public void AddLayer(EntityUid uid, BiomeComponent component, string id, IBiomeLayer addedLayer, int seedOffset = 0)
    {
        for (var i = 0; i < component.Layers.Count; i++)
        {
            var layer = component.Layers[i];

            if (layer is not BiomeDummyLayer dummy || dummy.ID != id)
                continue;

            var copy = _biomeSerialization.CreateCopy(addedLayer, notNullableOverride: true);
            if (copy is BiomeMetaLayer meta)
                meta.Layers = CopyLayers(ProtoManager.Index<BiomeTemplatePrototype>(meta.Template), new HashSet<string>());
            copy.Noise.SetSeed(copy.Noise.GetSeed() + seedOffset);
            component.Layers.Insert(i, copy);
            TerrainChanged(uid, component);
            break;
        }

        Dirty(uid, component);
    }

    public void AddMarkerLayer(EntityUid uid, BiomeComponent component, string marker)
    {
        component.MarkerLayers.Add(marker);
        Dirty(uid, component);
    }

    public void AddTemplate(EntityUid uid, BiomeComponent component, string id, BiomeTemplatePrototype template, int seedOffset = 0)
    {
        for (var i = 0; i < component.Layers.Count; i++)
        {
            var layer = component.Layers[i];

            if (layer is not BiomeDummyLayer dummy || dummy.ID != id)
                continue;

            var copies = CopyLayers(template, new HashSet<string>());
            for (var j = copies.Count - 1; j >= 0; j--)
            {
                var addedLayer = copies[j];
                addedLayer.Noise.SetSeed(addedLayer.Noise.GetSeed() + seedOffset);
                component.Layers.Insert(i, addedLayer);
            }

            TerrainChanged(uid, component);

            break;
        }

        Dirty(uid, component);
    }

    private void TerrainChanged(EntityUid uid, BiomeComponent biome)
    {
        InvalidateCompiledBiomes();
        biome.NaturalTiles.Clear();
        biome.TerrainRevision++;
        biome.FullStateTick = _biomeTiming.CurTick;
        biome.GroundChanges.Clear();
        if (biome.Ground is { Count: > 0 } ground)
            FreezeGround(uid, ground);

        var ev = new BiomeTerrainChangedEvent(uid);
        RaiseLocalEvent(ref ev);
    }

    private void FreezeGround(EntityUid uid, Dictionary<Vector2i, GroundChunk> ground)
    {
        var grid = Comp<MapGridComponent>(uid);
        foreach (var (origin, chunk) in ground)
        {
            if (chunk.Natural == 0)
                continue;
            var edits = chunk.Overrides == null ? new Dictionary<byte, Tile>() : new(chunk.Overrides);
            for (byte i = 0; i < CellCount; i++)
                if ((chunk.Natural & (1UL << i)) != 0)
                    edits[i] = _mapSystem.GetTileRef(uid, grid, CellIndex(origin, i)).Tile;
            ground[origin] = new GroundChunk(0, edits);
        }
    }
}
