using System.Numerics;
using Content.Shared._Mono.Atmos;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Placement;
using Robust.Client.Utility;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client.Atmos;

internal static class PipePlacementPreview
{
    public static void DrawGuides(in OverlayDrawArgs args, Vector2 center, Angle gridRotation)
    {
        var step = gridRotation.RotateVec(new Vector2(PipeLayerPlacement.Spacing));
        var color = new Color(0f, 0f, 0.5785f);
        for (var i = -2; i <= 2; i++)
            args.WorldHandle.DrawCircle(center + step * i, 0.05f, color);
    }

    public static void SetSprite(PlacementManager manager, IEntityManager entities, EntityPrototype prototype)
    {
        if (!prototype.TryComp<SpriteComponent>(out var sprite, entities.ComponentFactory))
            return;

        var sprites = entities.System<SpriteSystem>();
        var textures = new List<IDirectionalTextureProvider>();
        foreach (var layer in sprite.AllLayers)
        {
            if (layer.ActualRsi?.Path != null && layer.RsiState.Name != null)
                textures.Add(sprites.RsiStateLike(new SpriteSpecifier.Rsi(layer.ActualRsi.Path, layer.RsiState.Name)));
        }

        manager.PreparePlacementTexList(textures, sprite.NoRotation, prototype);
    }
}
