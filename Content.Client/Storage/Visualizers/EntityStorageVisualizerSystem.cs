using Content.Shared.Storage;
using Content.Shared.SprayPainter; // Mono
using Robust.Client.GameObjects;

namespace Content.Client.Storage.Visualizers;

// Mono
public sealed partial class EntityStorageVisualizerSystem : VisualizerSystem<EntityStorageVisualsComponent>
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<EntityStorageVisualsComponent, ComponentInit>(OnComponentInit);
    }

    /// <summary>
    /// Sets the base sprite to this layer. Exists to make the inheritance tree less boilerplate-y.
    /// </summary>
    private void OnComponentInit(EntityUid uid, EntityStorageVisualsComponent comp, ComponentInit args)
    {
        if (comp.StateBaseClosed == null)
            return;

        comp.StateBaseOpen ??= comp.StateBaseClosed;
        if (!TryComp<SpriteComponent>(uid, out var sprite))
            return;

        SpriteSystem.LayerSetRsiState((uid, sprite), StorageVisualLayers.Base, comp.StateBaseClosed);
    }

    protected override void OnAppearanceChange(EntityUid uid, EntityStorageVisualsComponent comp, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null
            || !AppearanceSystem.TryGetData<bool>(uid, StorageVisuals.Open, out var open, args.Component)
            || !SpriteSystem.LayerMapTryGet((uid, args.Sprite), StorageVisualLayers.Door, out var door, false))
            return;

        var visuals = AppearanceSystem.TryGetData<string>(uid, SprayPaintVisuals.Style, out var style, args.Component)
            ? ApplyPaint((uid, args.Sprite), comp, style)
            : comp;

        // Open/Closed state for the storage entity.
        if ((open ? comp.OpenDrawDepth : comp.ClosedDrawDepth) is { } depth)
            SpriteSystem.SetDrawDepth((uid, args.Sprite), depth);

        var doorState = open ? visuals.StateDoorOpen : visuals.StateDoorClosed;
        if (doorState != null)
            SpriteSystem.LayerSetRsiState((uid, args.Sprite), door, doorState);
        SpriteSystem.LayerSetVisible((uid, args.Sprite), door, doorState != null);

        var baseState = open ? visuals.StateBaseOpen ?? visuals.StateBaseClosed : visuals.StateBaseClosed;
        if (baseState != null)
            SpriteSystem.LayerSetRsiState((uid, args.Sprite), StorageVisualLayers.Base, baseState);
    }
}

public enum StorageVisualLayers : byte
{
    Base,
    Door
}
