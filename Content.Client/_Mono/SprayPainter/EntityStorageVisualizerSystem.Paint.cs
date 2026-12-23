using Content.Client.SprayPainter;
using Robust.Client.GameObjects;

namespace Content.Client.Storage.Visualizers;

public sealed partial class EntityStorageVisualizerSystem
{
    [Dependency] private SprayPainterSystem _painter = default!;

    private EntityStorageVisualsComponent ApplyPaint(Entity<SpriteComponent?> ent, EntityStorageVisualsComponent original, string style)
    {
        if (_painter.GetFinish(style) is not { Storage: { } visuals } finish)
            return original;

        if (visuals.StateBaseClosed == null)
        {
            SpriteSystem.SetBaseRsi(ent, finish.Rsi);
            return visuals;
        }

        if (SpriteSystem.TryGetLayer(ent, StorageVisualLayers.Base, out var body, false) && body.ActualRsi != finish.Rsi)
            SpriteSystem.LayerSetRsi(body, finish.Rsi, visuals.StateBaseClosed);
        if (visuals.StateDoorClosed != null && SpriteSystem.TryGetLayer(ent, StorageVisualLayers.Door, out var door, false)
            && door.ActualRsi != finish.Rsi)
            SpriteSystem.LayerSetRsi(door, finish.Rsi, visuals.StateDoorClosed);

        foreach (var layer in finish.Layers)
        {
            if (layer.MapKeys == null)
                continue;

            if (layer.MapKeys.Contains("enum.StorageVisualLayers.Base") && layer.Color is { } bodyColor)
                SpriteSystem.LayerSetColor(ent, StorageVisualLayers.Base, bodyColor);
            else if (layer.MapKeys.Contains("enum.StorageVisualLayers.Door") && layer.Color is { } doorColor)
                SpriteSystem.LayerSetColor(ent, StorageVisualLayers.Door, doorColor);
            else if (layer.MapKeys.Contains("decal1"))
                ApplyStripe(ent, "decal1", layer);
            else if (layer.MapKeys.Contains("decal2"))
                ApplyStripe(ent, "decal2", layer);
        }

        return visuals;
    }

    private void ApplyStripe(Entity<SpriteComponent?> ent, string key, PrototypeLayerData layer)
    {
        if (layer.State == null || !SpriteSystem.LayerMapTryGet(ent, key, out var index, false))
            return;

        SpriteSystem.LayerSetColor(ent, index, layer.Color ?? Color.White);
        SpriteSystem.LayerSetRsiState(ent, index, layer.State);
    }
}
