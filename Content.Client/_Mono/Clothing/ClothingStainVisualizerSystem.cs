using System.Numerics;
using Content.Client.Hands.Systems;
using Content.Client.Inventory;
using Content.Shared._Mono.Clothing;
using Content.Shared.Clothing;
using Content.Shared.Clothing.Components;
using Content.Shared.Hands;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Clothing;

public sealed partial class ClothingStainVisualizerSystem : VisualizerSystem<ClothingComponent>
{
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private const string StainShader = "MonoClothingStain";
    private const string DisplacedShader = "DisplacedStencilDraw";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ClothingStainVisualsComponent, EquipmentVisualsUpdatedEvent>(OnEquipped);
        SubscribeLocalEvent<ClothingStainVisualsComponent, HeldVisualsUpdatedEvent>(OnHeld);
    }

    protected override void OnAppearanceChange(EntityUid uid, ClothingComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite is not { } sprite)
            return;

        var changed = true;
        ClothingStainVisualsComponent? visuals = null;
        if (args.TryGetData(ClothingStainVisuals.Stain, out ClothingStain stain))
        {
            if (!EnsureComp<ClothingStainVisualsComponent>(uid, out visuals))
            {
                var seed = unchecked((uint) GetNetEntity(uid).Id * 0x9E3779B9u);
                visuals.Shader = _prototypes.Index<ShaderPrototype>(StainShader).InstanceUnique();
                visuals.Shader.SetParameter("frameSize", new Vector2(EyeManager.PixelsPerMeter));
                visuals.Shader.SetParameter("variation", new Vector4(
                    (seed & 1) == 0 ? -1 : 1,
                    ((seed >> 8) & 255) / 255f,
                    ((seed >> 16) & 255) / 255f,
                    (seed >> 24) / 255f));
            }

            changed = visuals.Stain != stain;
            if (changed)
            {
                visuals.Stain = stain;
                visuals.Shader.SetParameter("stain", visuals.Pigment);
            }
        }
        else if (!RemComp<ClothingStainVisualsComponent>(uid))
            return;

        for (var i = 0; i < sprite.LayerData.Count; i++)
            ApplyLayer(sprite, i, visuals);

        if (!changed || !_containers.TryGetContainingContainer(uid, out var container))
            return;

        if (TryComp<InventorySlotsComponent>(container.Owner, out var slots) &&
            slots.VisualLayerKeys.TryGetValue(container.ID, out var keys))
            ApplyToLayers(container.Owner, keys, visuals);
        else if (_hands.TryGetHeldVisualLayers(container.Owner, container.ID, out var heldKeys))
            ApplyToLayers(container.Owner, heldKeys, visuals);
    }

    private void OnEquipped(Entity<ClothingStainVisualsComponent> ent, ref EquipmentVisualsUpdatedEvent args)
    {
        ApplyToLayers(args.Equipee, args.RevealedLayers, ent.Comp);
    }

    private void OnHeld(Entity<ClothingStainVisualsComponent> ent, ref HeldVisualsUpdatedEvent args)
    {
        ApplyToLayers(args.User, args.RevealedLayers, ent.Comp);
    }

    private void ApplyToLayers(EntityUid holder, HashSet<string> keys, ClothingStainVisualsComponent? visuals)
    {
        if (keys.Count == 0 || !TryComp<SpriteComponent>(holder, out var sprite))
            return;

        foreach (var key in keys)
        {
            if (SpriteSystem.LayerMapTryGet((holder, sprite), key, out var index, false))
                ApplyLayer(sprite, index, visuals);
        }
    }

    private void ApplyLayer(SpriteComponent sprite, int index, ClothingStainVisualsComponent? visuals)
    {
        var layer = sprite.LayerData[index];
        if (layer.ShaderPrototype == StainShader)
        {
            if (visuals == null)
            {
                if (layer.Shader?.StencilTestEnabled == true)
                    sprite.LayerSetShader(index, DisplacedShader);
                else
                    sprite.LayerSetShader(index, null, null);
            }
            else if (layer.Shader is { Mutable: true } shader && shader != visuals.Shader)
                shader.SetParameter("stain", visuals.Pigment);
            return;
        }

        if (visuals == null || layer.Blank || layer.CopyToShaderParameters != null)
            return;

        var displaced = layer.ShaderPrototype == DisplacedShader;
        if (!displaced && (layer.ShaderPrototype != null || layer.Shader != null))
            return;

        var size = layer.PixelSize;
        var instance = visuals.Shader;
        if (displaced || size.X != EyeManager.PixelsPerMeter || size.Y != EyeManager.PixelsPerMeter)
        {
            instance = instance.Duplicate();
            instance.SetParameter("frameSize", (Vector2) size);
            if (displaced)
            {
                instance.Stencil = _prototypes.Index<ShaderPrototype>(DisplacedShader).Instance().Stencil;
                instance.SetParameter("displaced", true);
            }
        }

        sprite.LayerSetShader(index, instance, StainShader);
    }
}
